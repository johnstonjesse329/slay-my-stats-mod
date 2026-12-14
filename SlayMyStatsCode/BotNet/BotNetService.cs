using System.Diagnostics;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>Frame bytes to logits.</summary>
public interface IBotEngine : IDisposable
{
    BotInference Infer(byte[] frame);
}

/// <summary>The real engine: the tokenizer port and the ONNX network, both loaded from a folder whose files the manifest vouches for.</summary>
public sealed class OrtBotEngine : IBotEngine
{
    private readonly BotTokenizer _tokenizer;
    private readonly OnnxPolicy _policy;

    public OrtBotEngine(string dir, int threads = 2)
    {
        BotNetManifest m = BotNetManifest.Current;
        m.RequireDirectory(dir);
        _tokenizer = BotTokenizer.Load(m.PathOf(dir, "tok_params"));
        _policy = new OnnxPolicy(m.PathOf(dir, "model"), threads);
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

/// <summary>
/// The botnet logger's back half: ONE background worker with a bounded queue (the oldest entry goes when it is full, and is counted), which
/// tokenizes and runs the network for each captured screen and appends a JSON line. Created only by <see cref="Start"/> with the flag on; with it
/// off nothing is created, loaded, read or written. No game types, so the probe runs the same code.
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

    private readonly Func<IBotEngine> _engineFactory;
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
    private long _dropped, _processed, _errors, _submitted;

    /// <summary>True once the files verified and the engine is loaded; screens before that are not captured.</summary>
    public volatile bool Ready;

    /// <summary>The reason the service gave up (files do not match the manifest, the model would not load), or null.</summary>
    public volatile string? Refused;

    public string ManifestHash => BotNetManifest.Current.Hash;
    public long Dropped => Interlocked.Read(ref _dropped);
    public long Processed => Interlocked.Read(ref _processed);
    public long Errors => Interlocked.Read(ref _errors);
    public long Submitted => Interlocked.Read(ref _submitted);

    private BotNetService(Func<IBotEngine> engineFactory, Action<string> append, Action<string> log, string modVersion, int capacity)
    {
        _engineFactory = engineFactory;
        _append = append;
        _log = log;
        _modVersion = modVersion;
        _capacity = Math.Max(1, capacity);
        _thread = new Thread(Run) { IsBackground = true, Name = "SlayMyStats botnet", Priority = ThreadPriority.BelowNormal };
    }

    /// <summary>With <paramref name="flag"/> off: returns null and does nothing. On: starts the worker, which verifies and loads
    /// through <paramref name="engineFactory"/> before the first screen is taken, and sets <see cref="Current"/>.</summary>
    /// <param name="append">Writes one JSON line (without its newline) to the log.</param>
    public static BotNetService? Start(bool flag, Func<IBotEngine> engineFactory, Action<string> append, Action<string> log, string modVersion, int capacity = 8)
    {
        if (!flag) return null;
        var s = new BotNetService(engineFactory, append, log, modVersion, capacity);
        Interlocked.Increment(ref Starts);
        Current = s;
        s._thread.Start();
        return s;
    }

    /// <summary>Which runs are logged: a solo run of the Ironclad, the character the network was trained for (the flag and the verified files are the other two conditions).</summary>
    public static bool Eligible(int seats, string? characterId) =>
        seats == 1 && string.Equals(characterId, "IRONCLAD", StringComparison.OrdinalIgnoreCase);

    /// <summary>The game thread hands a captured screen over. Never blocks; a full queue drops its oldest entry.</summary>
    public void Submit(BotSnapshot snapshot)
    {
        Interlocked.Increment(ref _submitted);
        Enqueue(new ScreenItem(snapshot, DateTime.UtcNow, Stopwatch.GetTimestamp()));
    }

    public void Submit(BotChoice choice) => Enqueue(new ChoiceItem(choice, DateTime.UtcNow, Stopwatch.GetTimestamp()));

    private void Enqueue(Item item)
    {
        lock (_gate)
        {
            if (_stop) return;
            _queue.AddLast(item);
            while (_queue.Count > _capacity)
            {
                _queue.RemoveFirst();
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
            _engine = _engineFactory();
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
        BotSnapshot s = ((ScreenItem)item).Snapshot;
        double wait = Stopwatch.GetElapsedTime(item.Stamp).TotalMilliseconds;
        BotInference inf = _engine!.Infer(s.Frame);
        _append(BotNetLog.Screen(s, inf, wait, Dropped, _modVersion, ManifestHash));
        Interlocked.Increment(ref _processed);
    }

    public void Dispose()
    {
        _stop = true;
        _signal.Release();
        if (ReferenceEquals(Current, this)) Current = null;
        _thread.Join(2000);
        _engine?.Dispose();
    }
}
