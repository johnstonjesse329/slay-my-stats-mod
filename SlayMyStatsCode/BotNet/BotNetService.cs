using System.Diagnostics;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>Frame bytes to logits.</summary>
public interface IBotEngine : IDisposable
{
    BotInference Infer(byte[] frame);
}

/// <summary>The real engine for one character: the tokenizer port and the ONNX network, loaded from the botnet folder after the manifest vouched for the files.</summary>
public sealed class OrtBotEngine : IBotEngine
{
    private readonly BotTokenizer _tokenizer;
    private readonly OnnxPolicy _policy;

    public OrtBotEngine(string botnetDir, string character, int threads = 2)
    {
        BotNetManifest m = BotNetManifest.Current;
        BotNetManifest.CharacterEntry c = m.Require(character);
        m.RequireCharacter(botnetDir, c);
        _tokenizer = BotTokenizer.Load(BotNetManifest.PathOf(botnetDir, c, c.TokParams), c, m.SharedPath(botnetDir, "vocab"));
        _policy = new OnnxPolicy(BotNetManifest.PathOf(botnetDir, c, c.Model), c, threads);
    }

    public BotInference Infer(byte[] frame)
    {
        long t0 = Stopwatch.GetTimestamp();
        BotInputs inp = _tokenizer.Encode(frame);
        var onnx = inp.Tensors().Select(t => new OnnxInput(t.Name, t.Data, t.Shape)).ToList();
        long t1 = Stopwatch.GetTimestamp();
        (float[] logits, float value) = _policy.Run(onnx);
        long t2 = Stopwatch.GetTimestamp();
        return new BotInference(logits, value, Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds, Stopwatch.GetElapsedTime(t1, t2).TotalMilliseconds);
    }

    public void Dispose() => _policy.Dispose();
}

/// <summary>Which network runner builds a character's engine.</summary>
public enum BotEngineKind
{
    /// <summary>ONNX Runtime (native library).</summary>
    Ort,
    /// <summary>The plain-C# graph engine (BotNet/Graph): graph.json + weights.bin, no native code.</summary>
    Graph
}

/// <summary>The tokenizer port and the plain-C# graph engine for one character: loaded from the botnet folder after the manifest vouched for the files.</summary>
public sealed class GraphBotEngine : IBotEngine
{
    private readonly BotTokenizer _tokenizer;
    private readonly Graph.GraphExecutor _executor;

    public GraphBotEngine(string botnetDir, string character, int threads = 2)
    {
        BotNetManifest m = BotNetManifest.Current;
        BotNetManifest.CharacterEntry c = m.Require(character);
        m.RequireManagedCharacter(botnetDir, c);
        _tokenizer = BotTokenizer.Load(BotNetManifest.PathOf(botnetDir, c, c.TokParams), c, m.SharedPath(botnetDir, "vocab"));
        var model = Graph.GraphModel.Load(BotNetManifest.PathOf(botnetDir, c, c.Graph!), BotNetManifest.PathOf(botnetDir, c, c.Weights!));
        m.RequireGraph(model.Inputs.Select(i => (i.Name, OrtName(i.Type))).ToList(), model.Outputs.Select(o => o.Name).ToList());
        Graph.Ops.MaxDegree = Math.Max(1, threads);
        _executor = new Graph.GraphExecutor(model);
    }

    /// <summary>The element type names the manifest pins (the ONNX Runtime spelling).</summary>
    private static string OrtName(Graph.DType t) => t switch
    {
        Graph.DType.Float => "Float", Graph.DType.Int64 => "Int64", Graph.DType.Int32 => "Int32",
        Graph.DType.Int16 => "Int16", Graph.DType.UInt8 => "UInt8", _ => "Bool"
    };

    private static Graph.Tensor ToTensor((string Name, Array Data, long[] Shape) t)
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
        BotInputs inp = _tokenizer.Encode(frame);
        Graph.Tensor[] ins = inp.Tensors().Select(ToTensor).ToArray();
        long t1 = Stopwatch.GetTimestamp();
        Graph.Tensor[] outs = _executor.Run(ins);
        float[] logits = outs[0].F.ToArray();
        long cols = outs[0].Shape[^1];
        if (logits.Length != cols) logits = logits.AsSpan(0, (int)cols).ToArray();   // row 0, as the ONNX Runtime engine returns it
        float value = outs[1].F[0];
        long t2 = Stopwatch.GetTimestamp();
        return new BotInference(logits, value, Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds, Stopwatch.GetElapsedTime(t1, t2).TotalMilliseconds);
    }

    public void Dispose() { }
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
    private string? _engineCharacter;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _refusedCharacters = new(StringComparer.OrdinalIgnoreCase);
    private long _dropped, _processed, _errors, _submitted;

    /// <summary>True once the shared files (vocabulary, catalog) verified and loaded; screens before that are not captured.</summary>
    public volatile bool Ready;

    /// <summary>The reason the service gave up altogether (the shared files do not match the manifest), or null.</summary>
    public volatile string? Refused;

    /// <summary>True once a character's network was refused (files missing or not as pinned, model would not load); its screens are then skipped.</summary>
    public bool IsRefused(string character) => _refusedCharacters.ContainsKey(character);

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

    /// <summary>The engine kind named by the SMST_BOTNET_ENGINE environment variable ("graph" or "ort"); ONNX Runtime while it is unset.</summary>
    public static BotEngineKind KindFromEnvironment() =>
        string.Equals(Environment.GetEnvironmentVariable("SMST_BOTNET_ENGINE"), "graph", StringComparison.OrdinalIgnoreCase) ? BotEngineKind.Graph : BotEngineKind.Ort;

    /// <summary>The engine factory for <paramref name="kind"/>, to hand to <see cref="Start"/>.</summary>
    public static Func<string, IBotEngine> EngineFactory(BotEngineKind kind, string botnetDir, int threads = 2) => kind switch
    {
        BotEngineKind.Graph => character => new GraphBotEngine(botnetDir, character, threads),
        _ => character => new OrtBotEngine(botnetDir, character, threads)
    };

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
            _log($"Botnet log is off: {Refused}");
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
            return;
        }
        if (item is ReleaseItem)
        {
            DisposeEngine();
            return;
        }
        BotSnapshot s = ((ScreenItem)item).Snapshot;
        if (!EnsureEngine(s.Character)) return;
        double wait = Stopwatch.GetElapsedTime(item.Stamp).TotalMilliseconds;
        BotInference inf = _engine!.Infer(s.Frame);
        _append(BotNetLog.Screen(s, inf, wait, Dropped, _modVersion, ManifestHash));
        Interlocked.Increment(ref _processed);
    }

    private void DisposeEngine()
    {
        IBotEngine? e = _engine;
        _engine = null;
        Volatile.Write(ref _engineCharacter, null);
        e?.Dispose();
    }

    /// <summary>Loads the network for <paramref name="character"/> (one at a time: a different character's is disposed first). False when it is refused; that is logged once per character.</summary>
    private bool EnsureEngine(string character)
    {
        if (_engine != null && string.Equals(_engineCharacter, character, StringComparison.OrdinalIgnoreCase)) return true;
        DisposeEngine();
        if (_refusedCharacters.ContainsKey(character)) return false;
        try
        {
            _engine = _engineFactory(character);
            Volatile.Write(ref _engineCharacter, character);
            return true;
        }
        catch (Exception e)
        {
            string why = e is BotNetRefusedException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            _refusedCharacters[character] = why;
            _log($"Botnet log is off for {character}: {why}");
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
