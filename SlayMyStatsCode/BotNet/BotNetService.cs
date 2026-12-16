using System.Diagnostics;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>Frame bytes to logits.</summary>
public interface IBotEngine : IDisposable
{
    BotInference Infer(byte[] frame);

    /// <summary>The row (in the last inferred frame's action list) the player took, so the engine's loop-ban memory follows the run. Engines without one ignore it.</summary>
    void RecordTaken(int row) { }

    /// <summary>Whether the model was trained on co-op (its Mend and co-op inputs carry learned weights). False = unknown or untrained: co-op-only actions are masked
    /// out of the pick in multiplayer runs (<see cref="BotNetLog.CoopMask"/>).</summary>
    bool CoopTrained => false;
}

/// <summary>The tokenizer port and the plain-C# graph engine for one character: loaded from the botnet folder after the manifest vouched for the files.</summary>
public sealed class GraphBotEngine : IBotEngine
{
    private readonly BotTokenizer _tokenizer;
    private readonly Graph.GraphExecutor _executor;
    private readonly BotCycleState _cycle = new(); // one run's local seat: this service only captures the local player's screens

    /// <inheritdoc cref="IBotEngine.CoopTrained"/>
    public bool CoopTrained { get; }

    /// <summary>One line for the log: whether co-op-only picks are masked for this model, and why.</summary>
    public string CoopStatus { get; }

    public GraphBotEngine(string botnetDir, string character, int threads = 2)
    {
        BotNetManifest m = BotNetManifest.Current;
        BotNetManifest.CharacterEntry c = m.Require(character);
        m.RequireManagedCharacter(botnetDir, c);
        _tokenizer = BotTokenizer.Load(BotNetManifest.PathOf(botnetDir, c, c.TokParams), c, m.SharedPath(botnetDir, "vocab"), m.SharedPath(botnetDir, "removal_ratings"));
        var model = Graph.GraphModel.Load(BotNetManifest.PathOf(botnetDir, c, c.Graph), BotNetManifest.PathOf(botnetDir, c, c.Weights));
        m.RequireGraph(model.Inputs.Select(i => (i.Name, TypeName(i.Type))).ToList(), model.Outputs.Select(o => o.Name).ToList());
        Graph.Ops.MaxDegree = Math.Max(1, threads);
        _executor = new Graph.GraphExecutor(model);
        (CoopTrained, CoopStatus) = CoopTraining(model, _tokenizer);
    }

    /// <summary>True only when the mend gate and the co-op screen weights are non-zero and the tokenizer feeds both co-op inputs; anything missing is untrained.</summary>
    public static (bool Trained, string Why) CoopTraining(Graph.GraphModel model, BotTokenizer tok)
    {
        Graph.Tensor? Find(string name)
        {
            for (int i = 0; i < model.SlotNames.Length; i++)
                if (model.Initial[i] != null && (model.SlotNames[i] == name || model.SlotNames[i] == "net." + name)) return model.Initial[i];
            return null;
        }
        static bool AnyNonZero(Graph.Tensor t)
        {
            if (t.Type != Graph.DType.Float) return false;
            foreach (float f in t.F) if (f != 0f) return true;
            return false;
        }
        var why = new List<string>();
        Graph.Tensor? gate = Find("mend_target_gate"), screen = Find("coop_screen.weight");
        if (gate == null) why.Add("mend_target_gate missing");
        else if (!AnyNonZero(gate)) why.Add("mend_target_gate=0");
        if (screen == null) why.Add("coop_screen missing");
        else if (!AnyNonZero(screen)) why.Add("coop_screen all zero");
        if (!tok.CoopInputsOn) why.Add("tokenizer co-op inputs off");
        return why.Count == 0 ? (true, "co-op trained") : (false, "model not co-op trained: " + string.Join(", ", why));
    }

    /// <summary>The element type names the manifest pins (the spelling the manifest was written with).</summary>
    private static string TypeName(Graph.DType t) => t switch
    {
        Graph.DType.Float => "Float", Graph.DType.Int64 => "Int64", Graph.DType.Int32 => "Int32",
        Graph.DType.Int16 => "Int16", Graph.DType.UInt8 => "UInt8", _ => "Bool"
    };

    public static Graph.Tensor ToTensor((string Name, Array Data, long[] Shape) t)
    {
        Graph.DType dt = t.Data switch
        {
            long[] => Graph.DType.Int64, short[] => Graph.DType.Int16, bool[] => Graph.DType.Bool, float[] => Graph.DType.Float, int[] => Graph.DType.Int32,
            _ => throw new ArgumentException($"input {t.Name}: unsupported array type {t.Data.GetType()}")
        };
        int[] shape = t.Shape.Select(d => checked((int)d)).ToArray();
        var bytes = new byte[Buffer.ByteLength(t.Data)];
        Buffer.BlockCopy(t.Data, 0, bytes, 0, bytes.Length);
        return new Graph.Tensor(dt, shape, bytes);
    }

    public BotInference Infer(byte[] frame)
    {
        long t0 = Stopwatch.GetTimestamp();
        BotInputs inp = _tokenizer.Encode(frame, _cycle);
        Graph.Tensor[] ins = inp.Tensors().Select(ToTensor).ToArray();
        long t1 = Stopwatch.GetTimestamp();
        Graph.Tensor[] outs = _executor.Run(ins);
        float[] logits = outs[0].F.ToArray();
        long cols = outs[0].Shape[^1];
        if (logits.Length != cols) logits = logits.AsSpan(0, (int)cols).ToArray();   // row 0
        float value = outs[1].F[0];
        long t2 = Stopwatch.GetTimestamp();
        short[] hist = inp.History.Length >= BotCycleBan.Slots ? inp.History[^BotCycleBan.Slots..] : inp.History;
        return new BotInference(logits, value, Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds, Stopwatch.GetElapsedTime(t1, t2).TotalMilliseconds, hist);
    }

    public void RecordTaken(int row) => _cycle.Record(row);

    public void Dispose() => Graph.BufferPool.Clear();
}

/// <summary>
/// The botnet logger's back half: ONE background worker with a bounded queue (the oldest entry goes when it is full, and is counted), which
/// tokenizes and runs the network for each captured screen and appends a JSON line. Created only by <see cref="Start"/> with the flag on; with it
/// off nothing is created, loaded, read or written. One network is held at a time: the one for the character of the screens it is given, loaded on
/// the first screen of that character, kept while that character plays, disposed on <see cref="Release"/> (run end), a different character, or Dispose. No game types, so the probe runs the same code.
/// </summary>
public sealed class BotNetService : IDisposable
{
    /// <summary>Services started in this process (the flag-off test reads it).</summary>
    public static int Starts;

    /// <summary>The service the game's hooks feed; null while the flag is off or after a refusal.</summary>
    public static BotNetService? Current { get; private set; }

    private abstract record Item(DateTime Queued, long Stamp);
    private sealed record ScreenItem(BotSnapshot Snapshot, DateTime Queued, long Stamp) : Item(Queued, Stamp);
    private sealed record ChoiceItem(BotChoice Choice, DateTime Queued, long Stamp) : Item(Queued, Stamp);
    private sealed record ReleaseItem(DateTime Queued, long Stamp) : Item(Queued, Stamp);
    private sealed record PreloadItem(string Character, int Seats, DateTime Queued, long Stamp) : Item(Queued, Stamp);

    private readonly Func<string, IBotEngine> _engineFactory;
    private readonly Action? _loadShared;
    private readonly Action<string> _append;
    private readonly Action<string> _log;
    private readonly string _modVersion;
    private readonly int _capacity;
    private readonly object _gate = new();
    private readonly LinkedList<Item> _queue = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Thread _thread;
    private volatile bool _stop;
    private IBotEngine? _engine;
    private BotSnapshot? _lastShown;
    private long _takenUnmatched, _takenRecorded;

    /// <summary>Choices whose action was not on the frame it belonged to (nothing recorded), and choices recorded.</summary>
    public long TakenUnmatched => Interlocked.Read(ref _takenUnmatched);
    public long TakenRecorded => Interlocked.Read(ref _takenRecorded);
    private string? _engineCharacter;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _refusedCharacters = new(StringComparer.OrdinalIgnoreCase);
    private long _dropped, _processed, _errors, _submitted;

    /// <summary>Where the worker hands each screen's answer (the chosen legal action, or why there is none). Called on the worker's thread: the receiver
    /// moves it to the game thread. Null: nobody wants answers (logging only).</summary>
    public Action<BotAnswer>? OnAnswer { get; set; }

    /// <summary>True once the shared files (vocabulary, catalog) verified and loaded; screens before that are not captured.</summary>
    public volatile bool Ready;

    /// <summary>The reason the service gave up altogether (the shared files do not match the manifest), or null.</summary>
    public volatile string? Refused;

    /// <summary>True once a character's network was refused (files missing or not as pinned, model would not load); its screens are then skipped.</summary>
    public bool IsRefused(string character) => _refusedCharacters.ContainsKey(character);

    /// <summary>Why this character's network was refused, or null when it was not.</summary>
    public string? RefusalOf(string character) => _refusedCharacters.TryGetValue(character, out string? why) ? why : null;

    /// <summary>The character whose network is loaded right now, or null (the probe reads it).</summary>
    public string? LoadedCharacter => Volatile.Read(ref _engineCharacter);

    public string ManifestHash => BotNetManifest.Current.Hash;
    public long Dropped => Interlocked.Read(ref _dropped);
    public long Processed => Interlocked.Read(ref _processed);
    public long Errors => Interlocked.Read(ref _errors);
    public long Submitted => Interlocked.Read(ref _submitted);

    private BotNetService(Func<string, IBotEngine> engineFactory, Action? loadShared, Action<string> append, Action<string> log, string modVersion, int capacity)
    {
        _engineFactory = engineFactory;
        _loadShared = loadShared;
        _append = append;
        _log = log;
        _modVersion = modVersion;
        _capacity = Math.Max(1, capacity);
        _thread = new Thread(Run) { IsBackground = true, Name = "SlayMyStats botnet", Priority = ThreadPriority.BelowNormal };
    }

    /// <summary>With <paramref name="flag"/> off: returns null and does nothing. On: starts the worker, which runs <paramref name="loadShared"/>
    /// (verify and load the vocabulary) before the first screen is taken, and sets <see cref="Current"/>. <paramref name="engineFactory"/> builds
    /// the network for a character the first time a screen of that character arrives.</summary>
    /// <param name="append">Writes one JSON line (without its newline) to the log.</param>
    public static BotNetService? Start(bool flag, Func<string, IBotEngine> engineFactory, Action<string> append, Action<string> log, string modVersion, int capacity = 8, Action? loadShared = null)
    {
        if (!flag) return null;
        var s = new BotNetService(engineFactory, loadShared, append, log, modVersion, capacity);
        Interlocked.Increment(ref Starts);
        Current = s;
        s._thread.Start();
        return s;
    }

    /// <summary>The engine factory, to hand to <see cref="Start"/>.</summary>
    public static Func<string, IBotEngine> EngineFactory(string botnetDir, int threads = 2) => character => new GraphBotEngine(botnetDir, character, threads);

    /// <summary>Which runs are logged: a solo run of a character the manifest has a network for (the flag and the verified files are the other two conditions).</summary>
    public static bool Eligible(int seats, string? characterId) =>
        seats == 1 && BotNetManifest.Current.Find(characterId) != null;

    /// <summary>The game thread hands a captured screen over. Never blocks; a full queue drops its oldest entry.</summary>
    public void Submit(BotSnapshot snapshot)
    {
        Interlocked.Increment(ref _submitted);
        Enqueue(new ScreenItem(snapshot, DateTime.UtcNow, Stopwatch.GetTimestamp()));
    }

    public void Submit(BotChoice choice) => Enqueue(new ChoiceItem(choice, DateTime.UtcNow, Stopwatch.GetTimestamp()));

    /// <summary>A run started: the worker loads this character's network now, so the first screen does not wait for it.</summary>
    public void Preload(string character, int seats = 1) => Enqueue(new PreloadItem(character, seats, DateTime.UtcNow, Stopwatch.GetTimestamp()));

    /// <summary>The run ended: the worker disposes the loaded network once everything queued before this is written.</summary>
    public void Release() => Enqueue(new ReleaseItem(DateTime.UtcNow, Stopwatch.GetTimestamp()));

    private void Enqueue(Item item)
    {
        lock (_gate)
        {
            if (_stop) return;
            _queue.AddLast(item);
            while (_queue.Count > _capacity)
            {
                LinkedListNode<Item>? n = _queue.First;
                while (n != null && n.Value is ReleaseItem) n = n.Next; // a run-end marker is never the one dropped
                if (n == null) break;
                _queue.Remove(n);
                Interlocked.Increment(ref _dropped);
                if (n.Value is ScreenItem lost) Answer(lost.Snapshot, null, "failed");
            }
        }
        _signal.Release();
    }

    /// <summary>Waits until everything queued so far is written (the probe's way to read the log).</summary>
    public bool Drain(TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout && Refused == null)
        {
            lock (_gate)
                if (_queue.Count == 0 && Interlocked.Read(ref _busy) == 0) return true;
            Thread.Sleep(5);
        }
        return false;
    }

    private long _busy;

    private void Run()
    {
        try
        {
            _loadShared?.Invoke();
            Ready = true;
        }
        catch (Exception e)
        {
            Refused = e is BotNetRefusedException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            BotHealth.Down("ALL", $"the bot's shared files were refused: {Refused}");
            lock (_gate) _queue.Clear();
            return;
        }

        while (!_stop)
        {
            _signal.Wait();
            if (_stop) break;
            Item? item;
            lock (_gate)
            {
                item = _queue.First?.Value;
                if (item != null)
                {
                    _queue.RemoveFirst();
                    Interlocked.Exchange(ref _busy, 1);
                }
            }
            if (item == null) continue;
            try
            {
                Handle(item);
            }
            catch (Exception e)
            {
                Interlocked.Increment(ref _errors);
                long id = item is ScreenItem si ? si.Snapshot.ScreenId : item is ChoiceItem ci ? ci.Choice.ScreenId : -1;
                if (item is ScreenItem failed) Answer(failed.Snapshot, null, "failed");
                try { _append(BotNetLog.Error(id, $"{e.GetType().Name}: {e.Message}", _modVersion, ManifestHash)); } catch { /* the log itself is gone */ }
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        }
    }

    private void Handle(Item item)
    {
        if (item is ChoiceItem c)
        {
            _append(BotNetLog.Choice(c.Choice, _modVersion, ManifestHash));
            NoteTaken(c.Choice);
            return;
        }
        if (item is ReleaseItem)
        {
            _lastShown = null;
            DisposeEngine();
            return;
        }
        if (item is PreloadItem pre)
        {
            EnsureEngine(pre.Character, pre.Seats);
            return;
        }
        BotSnapshot s = ((ScreenItem)item).Snapshot;
        if (!EnsureEngine(s.Character, s.Seats))
        {
            Answer(s, null, "failed");
            return;
        }
        double wait = Stopwatch.GetElapsedTime(item.Stamp).TotalMilliseconds;
        BotInference inf = _engine!.Infer(s.Frame);
        Answer(s, inf, null);
        _lastShown = s;
        _append(BotNetLog.Screen(s, inf, wait, Dropped, _modVersion, ManifestHash, _engine!.CoopTrained));
        Interlocked.Increment(ref _processed);
    }

    /// <summary>Hands the answer for a screen to <see cref="OnAnswer"/>: the legal action with the best logit as an identity, or the reason there is none.</summary>
    private void Answer(BotSnapshot s, BotInference? inf, string? reason)
    {
        Action<BotAnswer>? to = OnAnswer;
        if (to == null) return;
        BotPickAction? pick = null;
        if (inf != null)
        {
            bool[]? mask = BotNetLog.CoopMask(s, _engine?.CoopTrained ?? false);
            (int best, _) = BotNetLog.Pick(inf.Logits, s.Actions.Count, mask);
            if (best >= 0) pick = BotPicks.Identify(s.Actions[best]);
            if (pick == null) reason = best < 0 && mask != null ? "skipped_coop_untrained" : "failed";
        }
        try
        {
            to(new BotAnswer(s.ScreenId, s.Revision, pick, pick == null ? reason ?? "failed" : null, BotPicks.NetOf(ManifestHash)));
        }
        catch (Exception e)
        {
            _log($"Botnet answer hand-off failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>The player's choice becomes the row of the frame it belonged to (same screen id and revision, same kind, id and ordinal); a choice that is not on that frame records nothing and is counted.</summary>
    private void NoteTaken(BotChoice c)
    {
        BotSnapshot? s = _lastShown;
        int row = -1;
        if (s != null && s.ScreenId == c.ScreenId && s.Revision == c.Revision)
            for (int i = 0; i < s.Actions.Count; i++)
                if (s.Actions[i].Kind == c.Kind && s.Actions[i].Id == c.Id && s.Actions[i].Ordinal == c.Ordinal) { row = i; break; }
        if (row < 0)
        {
            Interlocked.Increment(ref _takenUnmatched);
            return;
        }

        _engine?.RecordTaken(row);
        Interlocked.Increment(ref _takenRecorded);
    }

    private void DisposeEngine()
    {
        IBotEngine? e = _engine;
        _engine = null;
        Volatile.Write(ref _engineCharacter, null);
        e?.Dispose();
    }

    /// <summary>Loads the network for <paramref name="character"/> (one at a time: a different character's is disposed first). False when it is refused; that is logged once per character.</summary>
    private bool EnsureEngine(string character, int seats)
    {
        if (_engine != null && string.Equals(_engineCharacter, character, StringComparison.OrdinalIgnoreCase)) return true;
        DisposeEngine();
        if (_refusedCharacters.ContainsKey(character)) return false;
        try
        {
            _engine = _engineFactory(character);
            Volatile.Write(ref _engineCharacter, character);
            _log(_engine is GraphBotEngine g
                ? $"Botnet {character}: co-op-only picks {(g.CoopTrained ? "not masked (co-op trained)" : $"masked ({g.CoopStatus})")}"
                : $"Botnet {character}: co-op-only picks {(_engine.CoopTrained ? "not masked (co-op trained)" : "masked (model not known to be co-op trained)")}");
            // From the instance that answers the run's picks, so a READY line means this service can answer.
            BotHealth.Ready(character, _modVersion, ManifestHash, seats);
            return true;
        }
        catch (Exception e)
        {
            string why = e is BotNetRefusedException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            _refusedCharacters[character] = why;
            BotHealth.Down(character, why);
            return false;
        }
    }

    public void Dispose()
    {
        _stop = true;
        _signal.Release();
        if (ReferenceEquals(Current, this)) Current = null;
        _thread.Join(2000);
        DisposeEngine();
    }
}
