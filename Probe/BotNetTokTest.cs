using System.Diagnostics;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.Probe;

/// <summary>One decision of tok_fixture_342.bin (written by onnx_spike/export_tok_fixture.py, layout in its docstring).</summary>
public sealed class TokFixtureDecision
{
    public byte[] Frame = [];
    public int Kind, NActions;
    public (string Name, int Code, long[] Shape, Array Data)[] Inputs = [];
    public long[] OrtShape = [];
    public float[] OrtLogits = [];
    public float OrtValue;
    public int OrtArgmax;
    public float[] RunLogits = [];
    public float RunValue;
    public int Picked;
    public string Identity = "";

    public static List<TokFixtureDecision> Read(string path)
    {
        using var f = new BinaryReader(File.OpenRead(path));
        if (new string(f.ReadChars(8)) != "SMSTOK01") throw new InvalidDataException("bad tok fixture header");
        int n = f.ReadInt32();
        if (f.ReadInt32() != BotInputs.Names.Length) throw new InvalidDataException("input count mismatch");
        var list = new List<TokFixtureDecision>(n);
        for (int d = 0; d < n; d++)
        {
            var x = new TokFixtureDecision();
            x.Frame = f.ReadBytes(f.ReadInt32());
            x.Kind = f.ReadInt32();
            x.NActions = f.ReadInt32();
            x.Inputs = new (string, int, long[], Array)[BotInputs.Names.Length];
            for (int k = 0; k < x.Inputs.Length; k++)
            {
                int code = f.ReadInt32(), rank = f.ReadInt32();
                var shape = new long[rank];
                for (int i = 0; i < rank; i++) shape[i] = f.ReadInt32();
                long count = shape.Aggregate(1L, (a, b) => a * b);
                Array data;
                switch (code)
                {
                    case 2: { var a = new long[count]; for (long i = 0; i < count; i++) a[i] = f.ReadInt64(); data = a; break; }
                    case 4: { var a = new short[count]; for (long i = 0; i < count; i++) a[i] = f.ReadInt16(); data = a; break; }
                    case 5: { var a = new bool[count]; for (long i = 0; i < count; i++) a[i] = f.ReadByte() != 0; data = a; break; }
                    default: throw new InvalidDataException($"dtype code {code}");
                }

                x.Inputs[k] = (BotInputs.Names[k], code, shape, data);
            }

            int lr = f.ReadInt32();
            x.OrtShape = new long[lr];
            long lc = 1;
            for (int i = 0; i < lr; i++) { x.OrtShape[i] = f.ReadInt32(); lc *= x.OrtShape[i]; }
            x.OrtLogits = new float[lc];
            for (long i = 0; i < lc; i++) x.OrtLogits[i] = f.ReadSingle();
            x.OrtValue = f.ReadSingle();
            x.OrtArgmax = f.ReadInt32();
            x.RunLogits = new float[f.ReadInt32()];
            for (int i = 0; i < x.RunLogits.Length; i++) x.RunLogits[i] = f.ReadSingle();
            x.RunValue = f.ReadSingle();
            x.Picked = f.ReadInt32();
            x.Identity = System.Text.Encoding.UTF8.GetString(f.ReadBytes(f.ReadInt32()));
            list.Add(x);
        }

        return list;
    }
}

/// <summary>botnet-tok: frame bytes -> BotTokenizer -> the 11 tensors, compared with what the Python tokenizer produced
/// (dtype, shape and every value). botnet-e2e: the same tensors through the graph engine, argmax and logits against Python
/// ONNX Runtime fp32 on the expected tensors; the run's own pick (bf16 GPU) is reported separately.</summary>
public static class BotNetTokTest
{
    /// <summary>True when the fixture carries decisions of kinds other than card reward (5) and Ancient (6): it was exported whole, not target-only.</summary>
    private static bool HasWholeTrace(List<TokFixtureDecision> fx) => fx.Any(d => d.Kind is not (5 or 6));

    private static int Code(Array a) => a switch { long[] => 2, short[] => 4, bool[] => 5, _ => 0 };

    /// <summary>Where the pinned vocabulary sits on the author's machine; the tokenizer of a character with mask_dominated_potion_discard reads four ids from it.</summary>
    public const string DefaultVocab = @"E:\GitHub repos\spirenet\host\vocab\vocab.json";
    public const string DefaultRatings = @"E:\GitHub repos\spirenet\py\configs\removal-ratings.json";

    public static int SelfTest(string character, string fixturePath, string paramsPath, string? vocabPath = null)
    {
        BotNetManifest.CharacterEntry entry = BotNetManifest.Current.Require(character);
        Console.WriteLine($"character {entry.Id}, checkpoint {entry.CheckpointVersion}");
        var fx = TokFixtureDecision.Read(fixturePath);
        var sw = Stopwatch.StartNew();
        BotTokenizer tok = BotTokenizer.Load(paramsPath, entry, vocabPath ?? DefaultVocab, DefaultRatings);
        double loadMs = sw.Elapsed.TotalMilliseconds;
        var names = BotInputs.Names;
        var bad = new int[names.Length];
        var firstBad = new string?[names.Length];
        int decisionsOk = 0, errors = 0;
        var times = new List<double>();
        // The loop bans need every decision of the run in order. A fixture of the card-reward and Ancient decisions alone (tok_fixture_342: the
        // reward screens and everything else between them are not in it) has gaps, so Python's bans (a loop closed on a missing screen empties the
        // path) cannot be reproduced from it: such a fixture is compared on the first-visit masks, without the tracker.
        bool complete = HasWholeTrace(fx);
        Console.WriteLine(complete ? "fixture holds every decision of its run: the loop-ban tracker is fed" : "fixture holds only card-reward / Ancient decisions (gaps between them): compared without the loop-ban tracker");
        BotCycleState? cycle = complete ? new BotCycleState() : null;
        var badByKind = new SortedDictionary<int, int[]>();
        for (int d = 0; d < fx.Count; d++)
        {
            TokFixtureDecision x = fx[d];
            BotInputs got;
            try
            {
                sw.Restart();
                got = tok.Encode(x.Frame, cycle);
                cycle?.Record(x.Picked);
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            catch (Exception e)
            {
                errors++;
                Console.WriteLine($"decision {d}: {e.GetType().Name}: {e.Message}");
                continue;
            }

            var t = got.Tensors();
            bool ok = true;
            for (int k = 0; k < names.Length; k++)
            {
                var (name, code, shape, want) = x.Inputs[k];
                string? why = null;
                if (Code(t[k].Data) != code) why = $"dtype want {code} got {Code(t[k].Data)}";
                else if (!shape.SequenceEqual(t[k].Shape)) why = $"shape want [{string.Join(",", shape)}] got [{string.Join(",", t[k].Shape)}]";
                else
                {
                    long cnt = 0, first = -1;
                    for (long i = 0; i < want.Length; i++)
                        if (!Equals(want.GetValue(i), t[k].Data.GetValue(i))) { cnt++; if (first < 0) first = i; }
                    if (cnt > 0)
                        why = $"{cnt} of {want.Length} values differ, first at flat {first}: want {want.GetValue(first)} got {t[k].Data.GetValue(first)}";
                }

                if (why != null)
                {
                    ok = false;
                    bad[k]++;
                    firstBad[k] ??= $"decision {d} ({x.Identity}): {why}";
                }
            }

            if (ok) decisionsOk++;
            if (!badByKind.TryGetValue(x.Kind, out int[]? bk)) badByKind[x.Kind] = bk = new int[2];
            bk[0]++;
            if (!ok) bk[1]++;
        }

        // the comparison must see differences: decision d's tensors against decision d+1's expected ones may not all match
        // (neighbours whose own expected tensors are identical cannot be told apart by any comparison: not counted)
        int sensitive = 0, twins = 0;
        for (int d = 0; d + 1 < fx.Count; d++)
        {
            if (Enumerable.Range(0, names.Length).All(k => fx[d].Inputs[k].Shape.SequenceEqual(fx[d + 1].Inputs[k].Shape) &&
                    Enumerable.Range(0, fx[d].Inputs[k].Data.Length).All(i => Equals(fx[d].Inputs[k].Data.GetValue(i), fx[d + 1].Inputs[k].Data.GetValue(i))))) { twins++; continue; }
            var t = tok.Encode(fx[d].Frame).Tensors();
            for (int k = 0; k < names.Length; k++)
            {
                var want = fx[d + 1].Inputs[k];
                if (Code(t[k].Data) != want.Code || !want.Shape.SequenceEqual(t[k].Shape)) { sensitive++; break; }
                bool eq = true;
                for (long i = 0; i < want.Data.Length && eq; i++) eq = Equals(want.Data.GetValue(i), t[k].Data.GetValue(i));
                if (!eq) { sensitive++; break; }
            }
        }

        Console.WriteLine($"comparer sensitivity check: {sensitive} of {fx.Count - 1 - twins} distinct neighbouring decisions are told apart ({twins} identical pairs skipped)");
        times.Sort();
        Console.WriteLine($"tokenizer load {loadMs:F0} ms (sha256 checked)");
        Console.WriteLine($"decisions {fx.Count}: all 11 tensors identical on {decisionsOk}; encode errors {errors}");
        foreach (var kv in badByKind) Console.WriteLine($"  kind {kv.Key}: {kv.Value[0] - kv.Value[1]} of {kv.Value[0]} decisions identical");
        for (int k = 0; k < names.Length; k++)
            Console.WriteLine($"  {names[k],-9} mismatching decisions {bad[k]}" + (firstBad[k] != null ? $"  first: {firstBad[k]}" : ""));
        if (times.Count > 0)
            Console.WriteLine($"tokenize time per decision: median {times[times.Count / 2]:F2} ms, p95 {times[Math.Min(times.Count - 1, (int)Math.Ceiling(times.Count * 0.95) - 1)]:F2} ms, max {times[^1]:F2} ms");
        bool pass = decisionsOk == fx.Count && errors == 0 && sensitive == fx.Count - 1 - twins;
        Console.WriteLine(pass ? "PASS" : "FAIL");
        return pass ? 0 : 1;
    }

    /// <summary>Synthetic open-skip-return: a reward frame is shown, the player takes row r (opens an item), the same screen returns: row r is banned
    /// (history slot r+1). A different taken row at the second visit, a room change and Reset all leave no ban; the same frame without a state never has one.</summary>
    public static int LoopTest(string character, string fixturePath, string paramsPath, string vocabPath)
    {
        BotNetManifest.CharacterEntry entry = BotNetManifest.Current.Require(character);
        BotTokenizer tok = BotTokenizer.Load(paramsPath, entry, vocabPath, DefaultRatings);
        TokFixtureDecision? x = TokFixtureDecision.Read(fixturePath).FirstOrDefault(d => d.Kind == 4 && d.NActions >= 2);
        if (x == null) { Console.WriteLine("no reward frame with 2+ actions in the fixture"); return 1; }
        int fails = 0;
        void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) fails++; }
        static short[] Hist(BotInputs b) { var t = b.Tensors(); return (short[])t[^1].Data; }
        static bool Has(short[] h, int slot) => h.Skip(h.Length - BotCycleBan.Slots).Contains((short)slot);

        var st = new BotCycleState();
        short[] h1 = Hist(tok.Encode(x.Frame, st));
        int r = Enumerable.Range(0, x.NActions).First(i => !Has(h1, i + 1)); // a row the first visit does not already ban
        st.Record(r);
        short[] h2 = Hist(tok.Encode(x.Frame, st));
        Check(Has(h2, r + 1), $"the screen returning after row {r} was taken bans row {r}");
        Check(h2.Length == h1.Length && h2.Take(h2.Length - BotCycleBan.Slots).SequenceEqual(h1.Take(h1.Length - BotCycleBan.Slots)), "only the last 6 history slots change");
        st.Record(r);
        short[] h3 = Hist(tok.Encode(x.Frame, st));
        Check(Has(h3, r + 1), "a third visit keeps the ban");
        st.Reset();
        Check(Hist(tok.Encode(x.Frame, st)).SequenceEqual(h1), "after Reset the first-visit history returns");
        Check(Hist(tok.Encode(x.Frame)).SequenceEqual(h1), "no state: history equals the first visit");
        Console.WriteLine(fails == 0 ? "PASS" : "FAIL");
        return fails == 0 ? 0 : 1;
    }

    /// <param name="modelPath">the character's managed folder (graph.json + weights.bin)</param>
    public static int EndToEnd(string character, string fixturePath, string paramsPath, string modelPath, string? vocabPath = null)
    {
        BotNetManifest.CharacterEntry entry = BotNetManifest.Current.Require(character);
        Console.WriteLine($"character {entry.Id}, checkpoint {entry.CheckpointVersion}");
        var fx = TokFixtureDecision.Read(fixturePath);
        BotTokenizer tok = BotTokenizer.Load(paramsPath, entry, vocabPath ?? DefaultVocab, DefaultRatings);
        var graph = SlayMyStats.SlayMyStatsCode.BotNet.Graph.GraphModel.Load(Path.Combine(modelPath, "graph.json"), Path.Combine(modelPath, "weights.bin"));
        SlayMyStats.SlayMyStatsCode.BotNet.Graph.Ops.MaxDegree = 1;
        var exec = new SlayMyStats.SlayMyStatsCode.BotNet.Graph.GraphExecutor(graph);
        (float[] Logits, float Value) RunNet(BotInputs i)
        {
            var o = exec.Run(i.Tensors().Select(GraphBotEngine.ToTensor).ToArray());
            long cols = o[0].Shape[^1];
            return (o[0].F.Slice(0, (int)cols).ToArray(), o[1].F[0]);
        }
        BotCycleState? cycle = HasWholeTrace(fx) ? new BotCycleState() : null;
        var tokMs = new List<double>();
        var infMs = new List<double>();
        int argMasked = 0, argOrt = 0, argRun = 0, ortVsRunPick = 0, infPattern = 0, errors = 0;
        var byKind = new SortedDictionary<int, int[]>(); // kind -> frames, pattern diffs, argmax vs ORT, argmax vs run pick
        double maxDiff = 0, maxValDiff = 0;
        var sw = new Stopwatch();
        for (int d = 0; d < fx.Count; d++)
        {
            TokFixtureDecision x = fx[d];
            if (!byKind.TryGetValue(x.Kind, out int[]? kc)) byKind[x.Kind] = kc = new int[4];
            kc[0]++;
            try
            {
                sw.Restart();
                BotInputs inp = tok.Encode(x.Frame, cycle);
                cycle?.Record(x.Picked);
                tokMs.Add(sw.Elapsed.TotalMilliseconds);
                if (d == 0) for (int w = 0; w < 5; w++) RunNet(inp);
                sw.Restart();
                var (logits, value) = RunNet(inp);
                infMs.Add(sw.Elapsed.TotalMilliseconds);

                int n = x.OrtLogits.Length;
                if (logits.Length != n) { infPattern++; continue; }
                bool patternOk = true;
                for (int i = 0; i < n; i++)
                {
                    bool fa = float.IsFinite(logits[i]), fb = float.IsFinite(x.OrtLogits[i]);
                    if (fa != fb || (!fa && logits[i] != x.OrtLogits[i])) { patternOk = false; continue; }
                    if (fa) maxDiff = Math.Max(maxDiff, Math.Abs((double)logits[i] - x.OrtLogits[i]));
                }

                if (!patternOk)
                {
                    infPattern++; kc[1]++;
                    var diff = new List<string>();
                    for (int i = 0; i < n; i++) if (float.IsFinite(logits[i]) != float.IsFinite(x.OrtLogits[i])) diff.Add($"{i}:{(float.IsFinite(logits[i]) ? "cs-finite" : "ort-finite")}");
                    if (kc[1] <= 3) Console.WriteLine($"  pattern diff, decision {d} kind {x.Kind}, n {n}: {string.Join(" ", diff)}; identity of pick: {x.Identity}");
                }
                maxValDiff = Math.Max(maxValDiff, Math.Abs((double)value - x.OrtValue));
                int arg = 0;
                for (int i = 1; i < n; i++) if (logits[i] > logits[arg]) arg = i;
                int argLegal = -1; // C# argmax among the actions the Python path left legal (its cycle-ban / rules masks are history the frame does not carry)
                for (int i = 0; i < n; i++) if (float.IsFinite(x.OrtLogits[i]) && (argLegal < 0 || logits[i] > logits[argLegal])) argLegal = i;
                if (argLegal != x.OrtArgmax) argMasked++;
                if (arg != x.OrtArgmax) { argOrt++; kc[2]++; }
                if (arg != x.Picked) { argRun++; kc[3]++; }
                if (x.OrtArgmax != x.Picked) ortVsRunPick++;
            }
            catch (Exception e)
            {
                errors++;
                Console.WriteLine($"decision {d}: {e.GetType().Name}: {e.Message}");
            }
        }

        tokMs.Sort();
        infMs.Sort();
        double Med(List<double> l) => l.Count == 0 ? 0 : l[l.Count / 2];
        double P95(List<double> l) => l.Count == 0 ? 0 : l[Math.Min(l.Count - 1, (int)Math.Ceiling(l.Count * 0.95) - 1)];
        Console.WriteLine($"decisions {fx.Count}; errors {errors}");
        foreach (var kv in byKind) Console.WriteLine($"  kind {kv.Key}: frames {kv.Value[0]}, -inf pattern diffs {kv.Value[1]}, argmax != ORT {kv.Value[2]}, argmax != run pick {kv.Value[3]}");
        Console.WriteLine($"vs Python ORT fp32 on the expected tensors: argmax disagreements {argOrt}, -inf pattern diffs {infPattern}, max |logit diff| {maxDiff:G4}, max |value diff| {maxValDiff:G4}");
        Console.WriteLine($"C# argmax over the actions the Python path left legal differs from the ORT argmax on {argMasked}");
        Console.WriteLine($"vs the run's pick (bf16 GPU): C# argmax differs on {argRun}; Python ORT fp32 argmax differs on {ortVsRunPick}");
        Console.WriteLine($"time per decision (B=1, graph engine, 1 thread): tokenize median {Med(tokMs):F2} ms (p95 {P95(tokMs):F2}), inference median {Med(infMs):F1} ms (p95 {P95(infMs):F1})");
        bool pass = errors == 0 && argOrt == 0 && infPattern == 0 && maxDiff <= 1e-4 && tokMs.Count == fx.Count;
        Console.WriteLine(pass ? "PASS" : "FAIL");
        return pass ? 0 : 1;
    }
}
