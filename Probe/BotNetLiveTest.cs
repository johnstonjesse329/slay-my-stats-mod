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

    private static BotSnapshot Snap(TokFixtureDecision x, long id, int revision = 0)
    {
        var actions = new List<BotAction>();
        for (int i = 0; i < x.NActions; i++) actions.Add(new BotAction("pick_card", "card", $"CARD_{i}", i % 2, i));
        return new BotSnapshot(id, x.Kind == 5 ? "card_reward" : x.Kind == 6 ? "event" : $"kind{x.Kind}", revision, "SEED123", 7, 1, 10, 1, "IRONCLAD",
            x.Kind == 6 ? "NEOW" : null, x.Frame, actions, 1.25, DateTime.UtcNow);
    }

    private static string Bucket(string root)
    {
        string dir = Path.Combine(root, "botnet");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static int SelfTest(string fixturePath, string spikeDir, string vocabDir)
    {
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
        Console.WriteLine($"manifest hash {m.Hash}, {m.Files.Count} files, {m.OnnxInputs.Count} inputs, reset flags {m.ResetFlags}");

        // ---- flag off: nothing is created, loaded or written ----
        Console.WriteLine("flag off");
        int starts = BotNetService.Starts, created = OnnxPolicy.Created;
        bool factoryRan = false;
        string offLog = Path.Combine(tmp, "off.jsonl");
        BotNetService? off = BotNetService.Start(false, () => { factoryRan = true; throw new InvalidOperationException("must not run"); },
            line => File.AppendAllText(offLog, line), _ => { }, "test");
        Thread.Sleep(100);
        Check(off == null && BotNetService.Current == null, "Start(false) returns no service and sets no Current");
        Check(!factoryRan && BotNetService.Starts == starts && OnnxPolicy.Created == created, "no engine factory run, no service counted, no model loaded");
        Check(!File.Exists(offLog) && !Directory.Exists(tmp), "no file or folder touched");
        Check(BotNetNative.Folder == null, "native resolver not installed");
        Check(BotNetService.Eligible(1, "IRONCLAD") && !BotNetService.Eligible(2, "IRONCLAD") && !BotNetService.Eligible(1, "SILENT") && !BotNetService.Eligible(1, null),
            "eligible only for a solo Ironclad run");

        // ---- a stand-in mod folder: the native library flat beside the (here absent) mod .dll, as the build leaves it ----
        string modFolder = Path.Combine(tmp, "mod");
        Directory.CreateDirectory(modFolder);
        string nativeSource = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", "onnxruntime.dll");
        File.Copy(nativeSource, Path.Combine(modFolder, "onnxruntime.dll"));
        BotNetNative.Install(modFolder);
        Console.WriteLine($"native library setup: {BotNetNative.Mode} for {BotNetNative.Folder}");

        // ---- the botnet folder, as a player would have it: the five files next to the mod ----
        string dir = Bucket(tmp);
        File.Copy(Path.Combine(spikeDir, "ironclad_v2.1.onnx"), Path.Combine(dir, "ironclad_v2.1.onnx"));
        File.Copy(Path.Combine(spikeDir, "tok_params.bin"), Path.Combine(dir, "tok_params.bin"));
        File.Copy(Path.Combine(spikeDir, "tok_params.json"), Path.Combine(dir, "tok_params.json"));
        File.Copy(Path.Combine(vocabDir, "vocab.json"), Path.Combine(dir, "vocab.json"));
        File.Copy(Path.Combine(vocabDir, "catalog.json"), Path.Combine(dir, "catalog.json"));

        Console.WriteLine("manifest checks");
        var sw = Stopwatch.StartNew();
        m.RequireDirectory(dir);
        Check(true, $"all five files match the manifest ({sw.ElapsedMilliseconds} ms to hash 83 MB + 1.7 MB)");
        string bad = Path.Combine(tmp, "bad");
        Directory.CreateDirectory(bad);
        foreach (string f in Directory.GetFiles(dir)) if (!f.EndsWith(".onnx")) File.Copy(f, Path.Combine(bad, Path.GetFileName(f)));
        File.WriteAllBytes(Path.Combine(bad, "ironclad_v2.1.onnx"), new byte[10]);
        Check(Refuses(() => m.RequireFile("model", Path.Combine(bad, "ironclad_v2.1.onnx")), "ironclad_v2.1.onnx"), "a model of the wrong size is refused");
        Check(Refuses(() => new OnnxPolicy(Path.Combine(bad, "ironclad_v2.1.onnx")), "bytes"), "OnnxPolicy refuses it before opening");
        // same size, one byte different: caught by the hash
        byte[] json = File.ReadAllBytes(Path.Combine(dir, "tok_params.json"));
        json[100] ^= 1;
        File.WriteAllBytes(Path.Combine(bad, "tok_params.json"), json);
        Check(Refuses(() => BotTokenizer.Load(Path.Combine(dir, "tok_params.bin").Replace(dir, bad)), "tok_params.json"), "a tokenizer config with one byte changed is refused");
        byte[] vocab = File.ReadAllBytes(Path.Combine(dir, "vocab.json"));
        vocab[50] ^= 1;
        File.WriteAllBytes(Path.Combine(bad, "vocab.json"), vocab);
        Check(Refuses(() => m.RequireFile("vocab", Path.Combine(bad, "vocab.json")), "vocab.json"), "a vocabulary with one byte changed is refused");
        File.Delete(Path.Combine(bad, "catalog.json"));
        Check(Refuses(() => m.RequireFile("catalog", Path.Combine(bad, "catalog.json")), "not found"), "a missing catalog is refused");
        Check(Refuses(() => m.RequireGraph(m.OnnxInputs.Reverse().ToList(), m.OnnxOutputs), "network input"), "a graph with other inputs is refused");
        Check(Refuses(() => m.RequireGraph(m.OnnxInputs, ["value", "logits"]), "outputs"), "a graph with other outputs is refused");
        Check(Refuses(() => new OrtBotEngine(bad), "ironclad_v2.1.onnx"), "the engine refuses a folder with a wrong file");

        // a service whose files do not match: refused, never Ready, nothing logged
        string refLog = Path.Combine(tmp, "refused.jsonl");
        using (BotNetService? r = BotNetService.Start(true, () => new OrtBotEngine(bad), line => File.AppendAllText(refLog, line), _ => { }, "test"))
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
        BotNetService svc = BotNetService.Start(true, () => new OrtBotEngine(dir), line => { lock (gate) File.AppendAllText(log, line + "\n"); }, Console.WriteLine,
            "v-test", capacity: 1000)!;
        for (int i = 0; i < 600 && !svc.Ready && svc.Refused == null; i++) Thread.Sleep(50);
        Check(svc.Ready, $"service ready (engine loaded off-thread); refused: {svc.Refused}");
        Check(OnnxPolicy.Created == created + 1 && BotNetService.Starts == starts + 2, "one model loaded for the one working service");
        var submitUs = new List<double>();
        for (int d = 0; d < fx.Count; d++)
        {
            long t0 = Stopwatch.GetTimestamp();
            svc.Submit(Snap(fx[d], d + 1, d % 3));
            submitUs.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds * 1000);
        }
        svc.Submit(new BotChoice(5, 0, "card", "CARD_1", 0, 1, DateTime.UtcNow));
        Check(svc.Drain(TimeSpan.FromMinutes(3)), "queue drained");
        string[] lines = File.ReadAllLines(log);
        Check(lines.Length == fx.Count + 1 && svc.Dropped == 0 && svc.Errors == 0, $"{lines.Length} lines for {fx.Count} screens + 1 choice; dropped {svc.Dropped}, errors {svc.Errors}");

        int rtOk = 0, pickOk = 0, logitOk = 0, fieldsOk = 0;
        double maxDiff = 0;
        var tokMs = new List<double>();
        var infMs = new List<double>();
        string[] need = ["type", "time", "run_seed", "floor", "act", "ascension", "seats", "character", "screen", "event_id", "screen_id", "revision", "frame_bytes", "frame_b64",
            "actions", "logits", "value", "pick", "pick_action", "gap_top2", "capture_ms", "tokenize_ms", "inference_ms", "queue_wait_ms", "mod_version", "manifest_hash"];
        foreach (string line in lines.Where(l => l.Contains("\"type\":\"screen\"")))
        {
            using JsonDocument doc = JsonDocument.Parse(line);
            JsonElement r = doc.RootElement;
            int d = (int)r.GetProperty("screen_id").GetInt64() - 1;
            if (need.All(k => r.TryGetProperty(k, out _))) fieldsOk++;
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
        using BotNetService burst = BotNetService.Start(true, () => new OrtBotEngine(dir), line => { lock (gate) File.AppendAllText(burstLog, line + "\n"); }, _ => { }, "v-test", capacity: 8)!;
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

        // ---- where the native library came from ----
        string? native = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().FirstOrDefault(x => x.ModuleName.Equals("onnxruntime.dll", StringComparison.OrdinalIgnoreCase))?.FileName;
        Console.WriteLine($"  onnxruntime.dll loaded from {native}; resolver folder {BotNetNative.Folder}");
        Check(native != null && string.Equals(Path.GetDirectoryName(native), BotNetNative.Folder?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase), "the native library in use is the one in the mod folder, not the build's copy");

        Console.WriteLine(_fail == 0 ? "PASS" : $"FAIL ({_fail})");
        return _fail == 0 ? 0 : 1;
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
