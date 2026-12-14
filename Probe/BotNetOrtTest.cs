using System.Diagnostics;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.Probe;

/// <summary>Runs the spirenet Ironclad network through ONNX Runtime in C# and compares with the logits Python produced
/// (fixture written by onnx_spike/export_fixture.py). Fails on a logit off by more than 1e-4, a different -inf pattern or a
/// different argmax.</summary>
public static class BotNetOrtTest
{
    private static readonly string[] Names =
        ["types", "raw", "rel", "dest", "edges", "tok_mask", "act_mask", "kid_mask", "var_mask", "cond", "history"];

    public static int SelfTest(string character, string fixturePath, string modelPath)
    {
        BotNetManifest.CharacterEntry entry = BotNetManifest.Current.Require(character);
        Console.WriteLine($"character {entry.Id}, checkpoint {entry.CheckpointVersion}");
        using var f = new BinaryReader(File.OpenRead(fixturePath));
        if (new string(f.ReadChars(8)) != "SMSTFX01") { Console.WriteLine("bad fixture header"); return 1; }
        int n = f.ReadInt32();
        if (f.ReadInt32() != Names.Length) { Console.WriteLine("input count mismatch"); return 1; }

        var sw = Stopwatch.StartNew();
        using var policy = new OnnxPolicy(modelPath, entry, 4);
        double loadMs = sw.Elapsed.TotalMilliseconds;

        var diffs = new List<double>();
        var times = new List<double>();
        int argDis = 0, infDiff = 0, multiRow = 0;
        double maxDiff = 0;
        for (int d = 0; d < n; d++)
        {
            int b = f.ReadInt32();
            if (b != 1) multiRow++;
            var inputs = new List<OnnxInput>();
            foreach (string name in Names)
            {
                int code = f.ReadInt32();
                int rank = f.ReadInt32();
                var shape = new long[rank];
                for (int i = 0; i < rank; i++) shape[i] = f.ReadInt32();
                long count = shape.Aggregate(1L, (x, y) => x * y);
                Array data;
                switch (code)
                {
                    case 1: { var a = new float[count]; for (long i = 0; i < count; i++) a[i] = f.ReadSingle(); data = a; break; }
                    case 2: { var a = new long[count]; for (long i = 0; i < count; i++) a[i] = f.ReadInt64(); data = a; break; }
                    case 3: { var a = new int[count]; for (long i = 0; i < count; i++) a[i] = f.ReadInt32(); data = a; break; }
                    case 4: { var a = new short[count]; for (long i = 0; i < count; i++) a[i] = f.ReadInt16(); data = a; break; }
                    case 5: { var a = new bool[count]; for (long i = 0; i < count; i++) a[i] = f.ReadByte() != 0; data = a; break; }
                    default: throw new InvalidDataException($"dtype code {code}");
                }

                inputs.Add(new OnnxInput(name, data, shape));
            }

            int lr = f.ReadInt32();
            int lcount = 1;
            for (int i = 0; i < lr; i++) lcount *= f.ReadInt32();
            var refLogits = new float[lcount];
            for (int i = 0; i < lcount; i++) refLogits[i] = f.ReadSingle();
            int vc = f.ReadInt32();
            for (int i = 0; i < vc; i++) f.ReadSingle();
            int refArg = f.ReadInt32();

            if (d == 0) for (int w = 0; w < 5; w++) policy.Run(inputs);
            sw.Restart();
            var (logits, _) = policy.Run(inputs);
            times.Add(sw.Elapsed.TotalMilliseconds);

            if (logits.Length != refLogits.Length) { infDiff++; continue; }
            bool patternOk = true;
            double dm = 0;
            for (int i = 0; i < logits.Length; i++)
            {
                bool fa = float.IsFinite(logits[i]), fb = float.IsFinite(refLogits[i]);
                if (fa != fb || (!fa && logits[i] != refLogits[i])) { patternOk = false; continue; }
                if (fa) dm = Math.Max(dm, Math.Abs((double)logits[i] - refLogits[i]));
            }

            if (!patternOk) infDiff++;
            diffs.Add(dm);
            maxDiff = Math.Max(maxDiff, dm);
            int arg = 0;
            for (int i = 1; i < logits.Length; i++) if (logits[i] > logits[arg]) arg = i;
            if (arg != refArg) argDis++;
        }

        diffs.Sort();
        times.Sort();
        double p99 = diffs.Count == 0 ? 0 : diffs[Math.Min(diffs.Count - 1, (int)Math.Ceiling(diffs.Count * 0.99) - 1)];
        double med = times[times.Count / 2], p95 = times[Math.Min(times.Count - 1, (int)Math.Ceiling(times.Count * 0.95) - 1)];
        double peakMb = Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0;
        Console.WriteLine($"n={n} (multi-row decisions: {multiRow})");
        Console.WriteLine($"max |logit diff|={maxDiff:G4}  p99={p99:G4}");
        Console.WriteLine($"argmax disagreements={argDis}  -inf pattern diffs={infDiff}");
        Console.WriteLine($"time per decision (B=1, 4 threads, after 5 warm-ups): median {med:F1} ms, p95 {p95:F1} ms");
        Console.WriteLine($"model load {loadMs:F0} ms; peak working set {peakMb:F0} MB");
        bool ok = maxDiff <= 1e-4 && argDis == 0 && infDiff == 0 && diffs.Count == n;
        Console.WriteLine(ok ? "PASS" : "FAIL");
        return ok ? 0 : 1;
    }
}
