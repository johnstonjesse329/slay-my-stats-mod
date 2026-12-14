using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.Probe;

/// <summary>
/// botnet-live: the botnet log's back half, off the game. Recorded frames (the tokenizer fixture) go through the same service the game feeds:
/// flag off loads nothing; the files are checked against the manifest and a wrong one is refused; the log lines round-trip; a burst of screens
/// neither blocks the submitter nor loses count. The game-thread capture (BotScreen + encoder) needs the running game and is not run here.
/// </summary>
public static class BotNetLiveTest
{
    private static int _fail;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
        if (!ok) _fail++;
    }

    private static string _char = "IRONCLAD";

    private static BotSnapshot Snap(TokFixtureDecision x, long id, int revision = 0, string? character = null)
    {
        var actions = new List<BotAction>();
        for (int i = 0; i < x.NActions; i++) actions.Add(new BotAction("pick_card", "card", $"CARD_{i}", i % 2, i));
        return new BotSnapshot(id, x.Kind == 5 ? "card_reward" : x.Kind == 6 ? "event" : $"kind{x.Kind}", revision, "SEED123", 7, 1, 10, 1, character ?? _char,
            x.Kind == 6 ? "NEOW" : null, x.Frame, actions, 1.25, DateTime.UtcNow);
    }

    private static string Bucket(string root)
    {
        string dir = Path.Combine(root, "botnet");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>One character's checks over its own fixture; <paramref name="spikeDir"/> is that character's export folder, <paramref name="vocabDir"/> the shared vocabulary's.</summary>
    public static int SelfTest(string character, string fixturePath, string spikeDir, string vocabDir)
    {
        _char = character.ToUpperInvariant();
        string tmp = Path.Combine(Path.GetTempPath(), "smst-botnet-live-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            return Run(fixturePath, spikeDir, vocabDir, tmp);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { /* temp */ }
        }
    }

    private static int Run(string fixturePath, string spikeDir, string vocabDir, string tmp)
    {
        BotNetManifest m = BotNetManifest.Current;
        BotNetManifest.CharacterEntry ce = m.Require(_char);
        string ch = _char;
        Console.WriteLine($"manifest hash {m.Hash}, characters {string.Join(",", m.Characters.Keys)}, {m.NetInputs.Count} inputs; testing {ce.Id}: reset flags {ce.ResetFlags}, checkpoint {ce.CheckpointVersion}");

        // ---- flag off: nothing is created, loaded or written ----
        Console.WriteLine("flag off");
        int starts = BotNetService.Starts, engines = 0;
        Func<string, IBotEngine> Make(string folder) => c => { Interlocked.Increment(ref engines); return new GraphBotEngine(folder, c, 2); };
        bool factoryRan = false;
        string offLog = Path.Combine(tmp, "off.jsonl");
        BotNetService? off = BotNetService.Start(false, _ => { factoryRan = true; throw new InvalidOperationException("must not run"); },
            line => File.AppendAllText(offLog, line), _ => { }, "test");
        Thread.Sleep(100);
        Check(off == null && BotNetService.Current == null, "Start(false) returns no service and sets no Current");
        Check(!factoryRan && BotNetService.Starts == starts && engines == 0, "no engine factory run, no service counted, no model loaded");
        Check(!File.Exists(offLog) && !Directory.Exists(tmp), "no file or folder touched");
        Check(m.Characters.Keys.All(k => BotNetService.Eligible(1, k) && !BotNetService.Eligible(2, k)) && !BotNetService.Eligible(1, "NO_SUCH_CHARACTER") && !BotNetService.Eligible(1, null),
            "eligible only for a solo run of a character the manifest has");

        // ---- the botnet folder, as a player would have it: botnet\<character>\{model, tok_params.*} and botnet\vocab\{vocab, catalog} ----
        string dir = Bucket(tmp);
        Directory.CreateDirectory(Path.Combine(dir, ce.FolderName));
        Directory.CreateDirectory(Path.Combine(dir, "vocab"));
        string managed = Path.Combine(Path.GetFileName(spikeDir.TrimEnd('\\', '/')).Equals(ch, StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(spikeDir.TrimEnd('\\', '/'))! : spikeDir, "managed", ch.ToLowerInvariant());
        foreach (var e in new[] { ce.TokParams, ce.TokJson }) File.Copy(Path.Combine(spikeDir, e.Name), BotNetManifest.PathOf(dir, ce, e));
        foreach (var e in new[] { ce.Graph, ce.Weights }) File.Copy(Path.Combine(managed, e.Name), BotNetManifest.PathOf(dir, ce, e));
        foreach (var e in m.Shared.Values) File.Copy(Path.Combine(vocabDir, e.Name), Path.Combine(dir, "vocab", e.Name));

        Console.WriteLine("manifest checks");
        var sw = Stopwatch.StartNew();
        m.RequireShared(dir);
        m.RequireManagedCharacter(dir, ce);
        Check(true, $"all six files match the manifest ({sw.ElapsedMilliseconds} ms to hash the network files)");
        string bad = Path.Combine(tmp, "bad");
        Directory.CreateDirectory(Path.Combine(bad, ce.FolderName));
        Directory.CreateDirectory(Path.Combine(bad, "vocab"));
        foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            if (!f.EndsWith("weights.bin")) File.Copy(f, Path.Combine(bad, Path.GetRelativePath(dir, f)));
        string badModel = BotNetManifest.PathOf(bad, ce, ce.Weights);
        File.WriteAllBytes(badModel, new byte[10]);
        Check(Refuses(() => BotNetManifest.RequireFile(ce.Weights, badModel), ce.Weights.Name), "a weights file of the wrong size is refused");
        // same size, one byte different: caught by the hash
        string badJson = BotNetManifest.PathOf(bad, ce, ce.TokJson);
        byte[] json = File.ReadAllBytes(badJson);
        json[100] ^= 1;
        File.WriteAllBytes(badJson, json);
        Check(Refuses(() => BotTokenizer.Load(BotNetManifest.PathOf(bad, ce, ce.TokParams), ce), "tok_params.json"), "a tokenizer config with one byte changed is refused");
        string badVocab = Path.Combine(bad, "vocab", m.Shared["vocab"].Name);
        byte[] vocab = File.ReadAllBytes(badVocab);
        vocab[50] ^= 1;
        File.WriteAllBytes(badVocab, vocab);
        Check(Refuses(() => BotNetManifest.RequireFile(m.Shared["vocab"], badVocab), "vocab.json"), "a vocabulary with one byte changed is refused");
        string badCatalog = Path.Combine(bad, "vocab", m.Shared["catalog"].Name);
        File.Delete(badCatalog);
        Check(Refuses(() => BotNetManifest.RequireFile(m.Shared["catalog"], badCatalog), "not found"), "a missing catalog is refused");
        // another character's files do not pass for this one: the pins are per character
        foreach (var other in m.Characters.Values.Where(o => o.Id != ce.Id && o.Weights.Sha256 != ce.Weights.Sha256))
            Check(Refuses(() => BotNetManifest.RequireFile(other.Weights, BotNetManifest.PathOf(dir, ce, ce.Weights)), other.Weights.Name), $"{ce.Id}'s weights are refused as {other.Id}'s");
        Check(Refuses(() => m.RequireGraph(m.NetInputs.Reverse().ToList(), m.NetOutputs), "network input"), "a graph with other inputs is refused");
        Check(Refuses(() => m.RequireGraph(m.NetInputs, ["value", "logits"]), "outputs"), "a graph with other outputs is refused");
        Check(Refuses(() => new GraphBotEngine(bad, ch), ce.TokJson.Name), "the engine refuses a folder with a wrong file");
        Check(Refuses(() => new GraphBotEngine(dir, "NO_SUCH_CHARACTER"), "no entry"), "the engine refuses a character the manifest does not have");

        // a service whose files do not match: refused, never Ready, nothing logged
        string refLog = Path.Combine(tmp, "refused.jsonl");
        using (BotNetService? r = BotNetService.Start(true, Make(bad), line => File.AppendAllText(refLog, line), _ => { }, "test", loadShared: () => m.RequireShared(bad)))
        {
            for (int i = 0; i < 100 && r!.Refused == null; i++) Thread.Sleep(20);
            Check(r!.Refused != null && !r.Ready, "a service over a wrong folder ends refused and not ready: " + r.Refused);
            r.Submit(Snap(new TokFixtureDecision { Frame = [1], NActions = 1 }, 1));
            Thread.Sleep(50);
            Check(!File.Exists(refLog), "and writes nothing");
        }

        // ---- the live path over every recorded decision ----
        var fx = TokFixtureDecision.Read(fixturePath);
        string log = Path.Combine(tmp, "botnet_log.jsonl");
        object gate = new();
        BotNetService svc = BotNetService.Start(true, Make(dir), line => { lock (gate) File.AppendAllText(log, line + "\n"); }, Console.WriteLine,
            "v-test", capacity: 1000, loadShared: () => m.RequireShared(dir))!;
        for (int i = 0; i < 600 && !svc.Ready && svc.Refused == null; i++) Thread.Sleep(50);
        Check(svc.Ready, $"service ready (engine loaded off-thread); refused: {svc.Refused}");
        Check(engines == 0 && svc.LoadedCharacter == null, "no model loaded before the first screen");
        var submitUs = new List<double>();
        for (int d = 0; d < fx.Count; d++)
        {
            long t0 = Stopwatch.GetTimestamp();
            svc.Submit(Snap(fx[d], d + 1, d % 3));
            submitUs.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds * 1000);
        }
        svc.Submit(new BotChoice(5, 0, "card", "CARD_1", 0, 1, DateTime.UtcNow));
        Check(svc.Drain(TimeSpan.FromMinutes(3)), "queue drained");
        Check(engines == 1 && svc.LoadedCharacter == ch, $"one model loaded, on the first screen, for {ch}");
        svc.Release();
        Check(svc.Drain(TimeSpan.FromSeconds(10)) && svc.LoadedCharacter == null, "run end disposes the model");
        string[] lines = File.ReadAllLines(log);
        Check(lines.Length == fx.Count + 1 && svc.Dropped == 0 && svc.Errors == 0, $"{lines.Length} lines for {fx.Count} screens + 1 choice; dropped {svc.Dropped}, errors {svc.Errors}");

        int rtOk = 0, pickOk = 0, logitOk = 0, fieldsOk = 0, histOk = 0;
        double maxDiff = 0;
        var tokMs = new List<double>();
        var infMs = new List<double>();
        string[] need = ["type", "time", "run_seed", "floor", "act", "ascension", "seats", "character", "screen", "event_id", "screen_id", "revision", "frame_bytes", "frame_b64",
            "actions", "logits", "value", "history", "pick", "pick_action", "gap_top2", "capture_ms", "tokenize_ms", "inference_ms", "queue_wait_ms", "mod_version", "manifest_hash"];
        foreach (string line in lines.Where(l => l.Contains("\"type\":\"screen\"")))
        {
            using JsonDocument doc = JsonDocument.Parse(line);
            JsonElement r = doc.RootElement;
            int d = (int)r.GetProperty("screen_id").GetInt64() - 1;
            if (need.All(k => r.TryGetProperty(k, out _))) fieldsOk++;
            if (r.GetProperty("history") is { ValueKind: JsonValueKind.Array } hj && hj.GetArrayLength() == BotCycleBan.Slots && hj.EnumerateArray().All(e => e.ValueKind == JsonValueKind.Number)) histOk++;
            if (Convert.FromBase64String(r.GetProperty("frame_b64").GetString()!).AsSpan().SequenceEqual(fx[d].Frame) && r.GetProperty("revision").GetInt32() == d % 3
                && r.GetProperty("manifest_hash").GetString() == m.Hash && r.GetProperty("mod_version").GetString() == "v-test") rtOk++;
            float[] lg = r.GetProperty("logits").EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Null ? float.NegativeInfinity : e.GetSingle()).ToArray();
            int n = fx[d].NActions;
            bool ok = lg.Length == n && r.GetProperty("actions").GetArrayLength() == n;
            for (int i = 0; ok && i < n; i++)
            {
                float want = fx[d].OrtLogits[i];
                if (float.IsFinite(want)) { double df = Math.Abs(lg[i] - want); maxDiff = Math.Max(maxDiff, df); ok = df <= 1e-4; }
                else ok = !float.IsFinite(lg[i]);
            }
            if (ok) logitOk++;
            if (r.GetProperty("pick").GetInt32() == fx[d].OrtArgmax) pickOk++;
            tokMs.Add(r.GetProperty("tokenize_ms").GetDouble());
            infMs.Add(r.GetProperty("inference_ms").GetDouble());
        }
        Check(fieldsOk == fx.Count, $"every screen line has all {need.Length} fields ({fieldsOk}/{fx.Count})");
        Check(histOk == fx.Count, $"every screen line carries the {BotCycleBan.Slots} history slots as numbers ({histOk}/{fx.Count})");
        Check(rtOk == fx.Count, $"frame bytes, revision, version and manifest hash round-trip through the log ({rtOk}/{fx.Count})");
        Check(logitOk == fx.Count, $"logged logits equal the Python ORT logits on all legal actions, max |diff| {maxDiff:G3} ({logitOk}/{fx.Count})");
        Check(pickOk == fx.Count, $"logged pick equals Python ORT argmax ({pickOk}/{fx.Count})");
        Check(lines.Any(l => l.Contains("\"type\":\"choice\"") && l.Contains("\"id\":\"CARD_1\"")), "the choice line is written");
        tokMs.Sort();
        infMs.Sort();
        submitUs.Sort();
        Console.WriteLine($"  tokenize ms median {tokMs[tokMs.Count / 2]:F2} p95 {tokMs[(int)(tokMs.Count * 0.95)]:F2}; inference ms median {infMs[infMs.Count / 2]:F1} p95 {infMs[(int)(infMs.Count * 0.95)]:F1} (2 threads, background)");
        Console.WriteLine($"  Submit() on the calling thread: median {submitUs[submitUs.Count / 2]:F1} us, max {submitUs[^1]:F1} us");

        // ---- burst: rapid open / close / reroll, small queue ----
        Console.WriteLine("burst");
        string burstLog = Path.Combine(tmp, "burst.jsonl");
        long firstProcessed = svc.Processed;
        svc.Dispose();
        using BotNetService burst = BotNetService.Start(true, Make(dir), line => { lock (gate) File.AppendAllText(burstLog, line + "\n"); }, _ => { }, "v-test", capacity: 8, loadShared: () => m.RequireShared(dir))!;
        for (int i = 0; i < 600 && !burst.Ready; i++) Thread.Sleep(50);
        var worst = 0.0;
        int sent = 0;
        for (int round = 0; round < 40; round++)
            for (int k = 0; k < 10; k++)
            {
                long t0 = Stopwatch.GetTimestamp();
                burst.Submit(Snap(fx[(round * 10 + k) % fx.Count], 1000 + sent++, k));
                if (k % 3 == 2) burst.Submit(new BotChoice(1000 + sent - 1, k, "alt", "REROLL", 0, 1, DateTime.UtcNow));
                worst = Math.Max(worst, Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
            }
        Check(burst.Drain(TimeSpan.FromMinutes(2)), "burst drained");
        string[] bl = File.ReadAllLines(burstLog);
        int screens = bl.Count(l => l.Contains("\"type\":\"screen\""));
        Check(burst.Dropped > 0 && screens + burst.Dropped >= sent && screens == burst.Processed,
            $"sent {sent} screens in a tight loop with a queue of 8: {screens} logged, {burst.Dropped} dropped (screens and choices count alike), no exception");
        Check(worst < 5, $"the slowest Submit() in the burst took {worst:F3} ms");
        Check(bl.All(l => { try { JsonDocument.Parse(l).Dispose(); return true; } catch { return false; } }), "every line of the burst log is valid JSON");

        // ---- one network at a time, refusals per character (stand-in engines: no model needed) ----
        Console.WriteLine("character switching");
        burst.Dispose();
        var live = new List<string>();
        int disposed = 0, maxLive = 0;
        var logged = new List<string>();
        using (BotNetService sw2 = BotNetService.Start(true, c =>
        {
            if (c == "REFUSED") throw new BotNetRefusedException("files not as pinned");
            lock (live) { live.Add(c); maxLive = Math.Max(maxLive, live.Count); }
            return new Stub(() => { lock (live) { live.Remove(c); disposed++; } });
        }, line => { }, line => logged.Add(line), "v-test")!)
        {
            for (int i = 0; i < 200 && !sw2.Ready; i++) Thread.Sleep(10);
            TokFixtureDecision one = fx[0];
            sw2.Submit(Snap(one, 1, 0, "IRONCLAD")); sw2.Submit(Snap(one, 2, 0, "IRONCLAD"));
            sw2.Drain(TimeSpan.FromSeconds(5));
            Check(sw2.LoadedCharacter == "IRONCLAD" && maxLive == 1 && disposed == 0, "two screens of one character load one network and keep it");
            sw2.Submit(Snap(one, 3, 0, "REGENT"));
            sw2.Drain(TimeSpan.FromSeconds(5));
            Check(sw2.LoadedCharacter == "REGENT" && maxLive == 1 && disposed == 1, "a screen of another character disposes the first network before loading the second");
            sw2.Submit(Snap(one, 4, 0, "REFUSED")); sw2.Submit(Snap(one, 5, 0, "REFUSED"));
            sw2.Drain(TimeSpan.FromSeconds(5));
            Check(sw2.IsRefused("REFUSED") && logged.Count(l => l.Contains("REFUSED")) == 1 && sw2.Errors == 0, "a refused character is logged once and raises no error");
            sw2.Release();
            sw2.Drain(TimeSpan.FromSeconds(5));
            Check(sw2.LoadedCharacter == null && live.Count == 0, "run end leaves no network loaded");
        }

        // ---- the player's choice reaches the engine as the row of the frame it belonged to ----
        var takenRows = new List<int>();
        using (BotNetService st = BotNetService.Start(true, _ => new Stub(() => { }, takenRows), line => { }, line => { }, "v-test")!)
        {
            for (int i = 0; i < 200 && !st.Ready; i++) Thread.Sleep(10);
            TokFixtureDecision one = fx[0];
            st.Submit(Snap(one, 20, 0, "IRONCLAD"));
            st.Submit(new BotChoice(20, 0, "card", "CARD_1", 1, 1, DateTime.UtcNow));           // on the frame: row 1
            st.Submit(new BotChoice(20, 0, "card", "NOT_THERE", 0, 1, DateTime.UtcNow));        // not on the frame: nothing recorded
            st.Submit(new BotChoice(99, 0, "card", "CARD_0", 0, 0, DateTime.UtcNow));           // another screen: nothing recorded
            st.Drain(TimeSpan.FromSeconds(5));
            Check(takenRows.SequenceEqual([1]) && st.TakenRecorded == 1 && st.TakenUnmatched == 2, "a choice on the frame is recorded as its row; one that is not on it is counted, not recorded");
        }

        Console.WriteLine(_fail == 0 ? "PASS" : $"FAIL ({_fail})");
        return _fail == 0 ? 0 : 1;
    }

    private sealed class Stub(Action onDispose, List<int>? taken = null) : IBotEngine
    {
        public void RecordTaken(int row) { lock (taken!) taken.Add(row); }
        public BotInference Infer(byte[] frame) => new([0f], 0f, 0, 0);
        public void Dispose() => onDispose();
    }

    private static bool Refuses(Action a, string mentions)
    {
        try
        {
            a();
            return false;
        }
        catch (BotNetRefusedException e)
        {
            return e.Message.Contains(mentions, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
