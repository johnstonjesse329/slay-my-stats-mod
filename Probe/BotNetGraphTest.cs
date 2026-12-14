using System.Diagnostics;
using System.Text.Json;
using SlayMyStats.SlayMyStatsCode.BotNet;
using SlayMyStats.SlayMyStatsCode.BotNet.Graph;

namespace SlayMyStats.Probe;

/// <summary>
/// botnet-graph &lt;char|all&gt; [onnx_spike dir]: runs every fixture screen and every edge screen of a character through the plain-C# graph engine
/// and compares with the ONNX Runtime reference stored in the fixture. botnet-graph-nodes &lt;char&gt; &lt;fixture index&gt; [chained]: compares every node
/// output with the per-node dump of ORT (optimisations off); the default feeds each node ORT's own inputs so one wrong op cannot hide behind another.
/// </summary>
public static class BotNetGraphTest
{
    private const string DefaultSpike = @"E:\GitHub repos\slay-my-stats\local_data\sim_learn\spirenet\onnx_spike";
    private static readonly string[] All = ["ironclad", "regent", "necrobinder", "silent", "fool", "defect"];
    private static readonly string[] InputNames = ["types", "raw", "rel", "dest", "edges", "tok_mask", "act_mask", "kid_mask", "var_mask", "cond", "history"];

    public sealed class Screen
    {
        public required Tensor[] Inputs;
        public required int[] LogitShape;
        public required float[] Logits;
        public required float[] Value;
        public required int Argmax;
    }

    private static DType FromCode(int code) => code switch
    {
        1 => DType.Float, 2 => DType.Int64, 3 => DType.Int32, 4 => DType.Int16, 5 => DType.Bool,
        _ => throw new InvalidDataException($"dtype code {code}")
    };

    public static List<Screen> ReadFixture(string path)
    {
        using var f = new BinaryReader(File.OpenRead(path));
        if (new string(f.ReadChars(8)) != "SMSTFX01") throw new InvalidDataException($"{path}: bad header");
        int n = f.ReadInt32();
        if (f.ReadInt32() != InputNames.Length) throw new InvalidDataException($"{path}: input count");
        var res = new List<Screen>();
        for (int d = 0; d < n; d++)
        {
            f.ReadInt32(); // B
            var ins = new Tensor[InputNames.Length];
            for (int k = 0; k < ins.Length; k++)
            {
                DType dt = FromCode(f.ReadInt32());
                int rank = f.ReadInt32();
                var shape = new int[rank];
                for (int i = 0; i < rank; i++) shape[i] = f.ReadInt32();
                byte[] data = f.ReadBytes(Shapes.Count(shape) * DTypes.Size(dt));
                ins[k] = new Tensor(dt, shape, data);
            }
            int lr = f.ReadInt32();
            var ls = new int[lr];
            for (int i = 0; i < lr; i++) ls[i] = f.ReadInt32();
            var logits = new float[Shapes.Count(ls)];
            for (int i = 0; i < logits.Length; i++) logits[i] = f.ReadSingle();
            var value = new float[f.ReadInt32()];
            for (int i = 0; i < value.Length; i++) value[i] = f.ReadSingle();
            res.Add(new Screen { Inputs = ins, LogitShape = ls, Logits = logits, Value = value, Argmax = f.ReadInt32() });
        }
        return res;
    }

    public static string FixturePath(string spike, string ch)
    {
        if (ch == "ironclad") return Path.Combine(spike, "fixture_342.bin");
        string dir = Path.Combine(spike, ch);
        return Directory.GetFiles(dir, "fixture*.bin").Where(p => !Path.GetFileName(p).StartsWith("tok_")).OrderBy(p => p).First();
    }

    private static int Class(float v) => float.IsNaN(v) ? 0 : float.IsPositiveInfinity(v) ? 1 : float.IsNegativeInfinity(v) ? 2 : 3;

    private static int FirstMax(ReadOnlySpan<float> v)
    {
        int a = -1;
        for (int i = 0; i < v.Length; i++) if (!float.IsNaN(v[i]) && (a < 0 || v[i] > v[a])) a = i;
        return a;
    }

    private sealed class Stats
    {
        public int Pass, Fail, Runs;
        public long Alloc;
        public double MaxLogit, MaxValue;
        public double MinMargin = double.MaxValue;
        public readonly List<double> Ms = [];
        public readonly List<string> Problems = [];
    }

    private static double Pct(List<double> l, double p)
    {
        if (l.Count == 0) return 0;
        var s = l.OrderBy(x => x).ToList();
        return s[Math.Min(s.Count - 1, (int)Math.Ceiling(s.Count * p) - 1)];
    }

    private static long LivePeak;

    private static void RunScreens(GraphExecutor ex, List<Screen> screens, string label, Stats st, bool sampleMemory, ref long peakManaged)
    {
        for (int d = 0; d < screens.Count; d++)
        {
            Screen s = screens[d];
            string why = "";
            try
            {
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                var sw = Stopwatch.StartNew();
                Tensor[] outs = ex.Run(s.Inputs);
                st.Ms.Add(sw.Elapsed.TotalMilliseconds);
                st.Alloc += GC.GetAllocatedBytesForCurrentThread() - a0; st.Runs++;
                LivePeak = Math.Max(LivePeak, ex.LivePeakBytes);
                if (sampleMemory && (d % 7 == 0))
                {
                    int cnt = 0;
                    long pk = peakManaged;
                    long baseline = GC.GetTotalMemory(true);   // everything loaded (weights, fixtures), no garbage
                    ex.Run(s.Inputs, (_, _, _) => { if (++cnt % 16 == 0) pk = Math.Max(pk, GC.GetTotalMemory(false) - baseline); });
                    peakManaged = pk;
                }
                why = Check(ex.Model, s, outs, st);
            }
            catch (Exception e)
            {
                why = $"{e.GetType().Name}: {e.Message}";
            }
            if (why == "") st.Pass++;
            else { st.Fail++; st.Problems.Add($"{label} screen {d}: {why}"); }
        }
    }

    private static string Check(GraphModel m, Screen s, Tensor[] outs, Stats st)
    {
        var why = new List<string>();
        if (m.Outputs[0].Name != "logits" || m.Outputs[1].Name != "value") why.Add($"output names {string.Join(",", m.Outputs.Select(o => o.Name))}");
        Tensor lg = outs[0], val = outs[1];
        if (lg.Type != DType.Float || !lg.Shape.SequenceEqual(s.LogitShape)) why.Add($"logits {lg}, reference [{string.Join(",", s.LogitShape)}]");
        else
        {
            ReadOnlySpan<float> got = lg.F, rf = s.Logits;
            double dm = 0;
            for (int i = 0; i < got.Length; i++)
            {
                if (Class(got[i]) != Class(rf[i])) { why.Add($"logit {i}: {got[i]} vs reference {rf[i]} (class)"); continue; }
                if (Class(rf[i]) == 3)
                {
                    double d = Math.Abs((double)got[i] - rf[i]);
                    dm = Math.Max(dm, d);
                    if (d > 1e-4) why.Add($"logit {i}: {got[i]} vs {rf[i]} (diff {d:G3})");
                }
                else if (Class(rf[i]) != 0 && got[i] != rf[i]) why.Add($"logit {i}: {got[i]} vs {rf[i]}");
            }
            st.MaxLogit = Math.Max(st.MaxLogit, dm);
            int a = FirstMax(got), ra = FirstMax(rf);
            if (a != ra || ra != s.Argmax) why.Add($"argmax {a} vs reference {ra} (stored {s.Argmax})");
            var fin = rf.ToArray().Where(float.IsFinite).OrderByDescending(v => v).ToArray();
            if (fin.Length > 1) st.MinMargin = Math.Min(st.MinMargin, (double)fin[0] - fin[1]);
        }
        if (val.Type != DType.Float || val.Count != s.Value.Length) why.Add($"value {val}");
        else
            for (int i = 0; i < val.Count; i++)
            {
                float g = val.F[i], r = s.Value[i];
                if (Class(g) != Class(r)) { why.Add($"value class {g} vs {r}"); continue; }
                if (Class(r) == 3)
                {
                    double d = Math.Abs((double)g - r);
                    st.MaxValue = Math.Max(st.MaxValue, d);
                    if (d > 1e-4) why.Add($"value {g} vs {r} (diff {d:G3})");
                }
            }
        return string.Join("; ", why.Take(4));
    }

    public static int SelfTest(string which, string? spikeDir)
    {
        string spike = spikeDir ?? DefaultSpike;
        string[] chars = which == "all" ? All : [which];
        bool ok = true;
        var rows = new List<string>();
        foreach (string ch in chars)
        {
            string dir = Path.Combine(spike, "managed", ch);
            Ops.MaxDegree = int.TryParse(Environment.GetEnvironmentVariable("SMST_GRAPH_THREADS"), out int th) ? th : 1;
            
            LivePeak = 0;
            var sw = Stopwatch.StartNew();
            GraphModel model = GraphModel.Load(Path.Combine(dir, "graph.json"), Path.Combine(dir, "weights.bin"));
            double loadMs = sw.Elapsed.TotalMilliseconds;
            long mem0 = GC.GetTotalMemory(true);
            GraphExecutor.ResetPool();
            var ex = new GraphExecutor(model);
            List<Screen> fx = ReadFixture(FixturePath(spike, ch)), edge = ReadFixture(Path.Combine(dir, "edge.bin"));
            ex.Run(fx[0].Inputs); // warm-up (JIT), not timed
            long peak = 0;   // peak managed bytes above the loaded weights and fixtures, sampled during runs
            { long a0 = GC.GetAllocatedBytesForCurrentThread(); ex.Run(fx[0].Inputs); Console.WriteLine($"  allocated per run {(GC.GetAllocatedBytesForCurrentThread() - a0) / 1048576.0:F1} MB"); }
            var sf = new Stats();
            var se = new Stats();
            RunScreens(ex, fx, "fixture", sf, true, ref peak);
            RunScreens(ex, edge, "edge", se, false, ref peak);
            var all = sf.Ms.Concat(se.Ms).ToList();
            double peakWs = Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0;
            Console.WriteLine($"{ch}: nodes {model.Nodes.Length}, load {loadMs:F0} ms, managed {mem0 / 1048576.0:F0} MB after load, peak above loaded {peak / 1048576.0:F0} MB, live intermediates peak {LivePeak / 1048576.0:F1} MB (process peak working set so far {peakWs:F0} MB)");
            foreach (string p in sf.Problems.Concat(se.Problems).Take(12)) Console.WriteLine("  FAIL " + p);
            rows.Add($"{ch,-12} fixture {sf.Pass}/{sf.Pass + sf.Fail}  edge {se.Pass}/{se.Pass + se.Fail}  max|logit diff| {Math.Max(sf.MaxLogit, se.MaxLogit):G3}  max|value diff| {Math.Max(sf.MaxValue, se.MaxValue):G3}  " +
                     $"min top-2 margin {Math.Min(sf.MinMargin, se.MinMargin):G3}  ms/screen median {Pct(all, 0.5):F1} p95 {Pct(all, 0.95):F1}  load {loadMs:F0} ms  alloc/run {(sf.Alloc + se.Alloc) / Math.Max(1, sf.Runs + se.Runs) / 1048576.0:F1} MB  peak above loaded {peak / 1048576.0:F0} MB  live {LivePeak / 1048576.0:F1} MB");
            if (sf.Fail + se.Fail > 0) ok = false;
        }
        foreach (string r in rows) Console.WriteLine(r);
        Console.WriteLine(ok ? "PASS" : "FAIL");
        return ok ? 0 : 1;
    }

    /// <summary>botnet-engine &lt;char&gt; &lt;tok fixture&gt; &lt;botnet dir&gt;: the staged files (manifest-pinned graph.json, weights.bin, tokenizer files, vocabulary) through
    /// <see cref="GraphBotEngine"/>: frame bytes in, logits and value out, compared with the ORT reference stored in the tokenizer fixture.</summary>
    public static int EngineCheck(string ch, string tokFixture, string botnetDir)
    {
        BotNetManifest m = BotNetManifest.Current;
        var sw = Stopwatch.StartNew();
        using var engine = new GraphBotEngine(botnetDir, ch, 1);
        double loadMs = sw.Elapsed.TotalMilliseconds;
        var fx = TokFixtureDecision.Read(tokFixture);
        int bad = 0, argBad = 0;
        double maxLogit = 0, maxValue = 0;
        var ms = new List<double>();
        for (int d = 0; d < fx.Count; d++)
        {
            sw.Restart();
            BotInference inf = engine.Infer(fx[d].Frame);
            ms.Add(sw.Elapsed.TotalMilliseconds);
            TokFixtureDecision x = fx[d];
            if (inf.Logits.Length != x.OrtLogits.Length) { bad++; continue; }
            bool ok = true;
            for (int i = 0; i < inf.Logits.Length; i++)
            {
                if (Class(inf.Logits[i]) != Class(x.OrtLogits[i])) { ok = false; continue; }
                if (Class(x.OrtLogits[i]) == 3) { double df = Math.Abs((double)inf.Logits[i] - x.OrtLogits[i]); maxLogit = Math.Max(maxLogit, df); if (df > 1e-4) ok = false; }
            }
            maxValue = Math.Max(maxValue, Math.Abs((double)inf.Value - x.OrtValue));
            if (Math.Abs((double)inf.Value - x.OrtValue) > 1e-4) ok = false;
            if (FirstMax(inf.Logits) != x.OrtArgmax) { argBad++; ok = false; }
            if (!ok) bad++;
        }
        Console.WriteLine($"{m.Require(ch).Id}: engine from {botnetDir}: {fx.Count} frames, {bad} off, argmax differs {argBad}, max |logit diff| {maxLogit:G3}, max |value diff| {maxValue:G3}, " +
                          $"engine load {loadMs:F0} ms, tokenize+infer median {Pct(ms, 0.5):F1} ms p95 {Pct(ms, 0.95):F1} ms");
        bool pass = bad == 0 && fx.Count > 0;
        Console.WriteLine(pass ? "PASS" : "FAIL");
        return pass ? 0 : 1;
    }

    /// <summary>Time per op type over the first screens of a character (where the milliseconds go).</summary>
    public static int Profile(string ch, int screens)
    {
        string dir = Path.Combine(DefaultSpike, "managed", ch);
        Ops.MaxDegree = int.TryParse(Environment.GetEnvironmentVariable("SMST_GRAPH_THREADS"), out int th) ? th : 1;
        var model = GraphModel.Load(Path.Combine(dir, "graph.json"), Path.Combine(dir, "weights.bin"));
        var ex = new GraphExecutor(model);
        List<Screen> fx = ReadFixture(FixturePath(DefaultSpike, ch));
        ex.Run(fx[0].Inputs);
        var total = new Dictionary<string, double>();
        var perNode = new Dictionary<int, double>();
        var desc = new Dictionary<int, string>();
        for (int d = 0; d < Math.Min(screens, fx.Count); d++)
        {
            long last = Stopwatch.GetTimestamp();
            ex.Run(fx[d].Inputs, (i, n, o) =>
            {
                long now = Stopwatch.GetTimestamp();
                double ms = Stopwatch.GetElapsedTime(last, now).TotalMilliseconds;
                last = now;
                total[n.Op] = total.GetValueOrDefault(n.Op) + ms;
                perNode[i] = perNode.GetValueOrDefault(i) + ms;
                if (d == 3) desc[i] = $"{i} {n.Name} {string.Join(" ", n.In.Select(s => s < 0 ? "-" : model.Initial[s]?.ToString() ?? "t"))} -> {string.Join(" ", o.Select(t => t?.ToString()))}";
            });
        }
        {
            var al = new Dictionary<string, long>(); long prev = GC.GetAllocatedBytesForCurrentThread();
            ex.Run(fx[Math.Min(3, fx.Count - 1)].Inputs, (i, n, o) => { long now = GC.GetAllocatedBytesForCurrentThread(); al[n.Op] = al.GetValueOrDefault(n.Op) + now - prev; prev = GC.GetAllocatedBytesForCurrentThread(); });
            foreach (var (op, b) in al.OrderByDescending(kv => kv.Value).Take(12)) Console.WriteLine($"  alloc {op,-20} {b / 1048576.0:F2} MB");
        }
        foreach (var (op, ms) in total.OrderByDescending(kv => kv.Value).Take(14)) Console.WriteLine($"  {op,-20} {ms / screens,8:F2} ms/screen");
        foreach (var (i, ms) in perNode.OrderByDescending(w => w.Value).Take(10)) Console.WriteLine($"  {ms / screens:F2} ms  {desc.GetValueOrDefault(i)}");
        return 0;
    }

    // ---------------------------------------------------------------- per-node comparison

    private sealed record Ref(string Name, string Node, string Op, string Dtype, int[] Shape, long Offset, long Length);

    private static DType RefType(string s) => s switch
    {
        "float32" => DType.Float, "int64" => DType.Int64, "int32" => DType.Int32, "int16" => DType.Int16, "uint8" => DType.UInt8, "bool" => DType.Bool,
        _ => throw new InvalidDataException(s)
    };

    /// <summary>Compares every node output of fixture screen <paramref name="index"/> with nodes_&lt;index&gt;.bin. Exact for integer / bool / uint8 tensors; float is
    /// reported as max abs / max rel difference and flagged beyond 1e-5 + 1e-4 * |reference|.</summary>
    public static int NodeCheck(string ch, int index, string? spikeDir, bool chained)
    {
        string spike = spikeDir ?? DefaultSpike;
        string dir = Path.Combine(spike, "managed", ch);
        GraphModel model = GraphModel.Load(Path.Combine(dir, "graph.json"), Path.Combine(dir, "weights.bin"));
        Screen screen = ReadFixture(FixturePath(spike, ch))[index];
        string stem = Path.Combine(dir, $"nodes_{index:D4}");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(stem + ".json"));
        var refs = new Dictionary<string, Ref>();
        foreach (JsonElement t in doc.RootElement.GetProperty("tensors").EnumerateArray())
            refs[t.GetProperty("name").GetString()!] = new Ref(t.GetProperty("name").GetString()!, t.GetProperty("node").GetString()!, t.GetProperty("op").GetString()!,
                t.GetProperty("dtype").GetString()!, t.GetProperty("shape").EnumerateArray().Select(d => d.GetInt32()).ToArray(), t.GetProperty("offset").GetInt64(), t.GetProperty("length").GetInt64());
        using FileStream bin = File.OpenRead(stem + ".bin");
        Tensor Load(Ref r)
        {
            var b = new byte[r.Length];
            bin.Position = r.Offset;
            bin.ReadExactly(b);
            // the dump writes a scalar as shape [1]; the graph declares which tensors are scalars
            int[] shape = r.Shape.Length == 1 && r.Shape[0] == 1 && model.DeclaredRanks.TryGetValue(r.Name, out int rk) && rk == 0 ? [] : r.Shape;
            return new Tensor(RefType(r.Dtype), shape, b);
        }

        var perOp = new SortedDictionary<string, (int N, double MaxAbs, double MaxRel, int Bad)>();
        int firstBad = -1, bad = 0, compared = 0;
        var report = new List<string>();

        void Compare(int i, GNode n, int k, Tensor got)
        {
            string name = model.SlotNames[n.Out[k]];
            if (!refs.TryGetValue(name, out Ref? r)) return;
            Tensor want = Load(r);
            compared++;
            double maxAbs = 0, maxRel = 0;
            string issue = "";
            if (got.Type != want.Type || !got.Shape.SequenceEqual(want.Shape)) issue = $"{got} vs reference {want}";
            else if (got.Type != DType.Float)
            {
                if (!got.Data.AsSpan().SequenceEqual(want.Data)) issue = "integer / bool contents differ";
            }
            else
            {
                Span<float> g = got.F, w = want.F;
                for (int j = 0; j < g.Length; j++)
                {
                    if (Class(g[j]) != Class(w[j])) { issue = $"element {j}: {g[j]} vs reference {w[j]}"; break; }
                    if (Class(w[j]) != 3) { if (Class(w[j]) != 0 && g[j] != w[j]) { issue = $"element {j}: {g[j]} vs {w[j]}"; break; } continue; }
                    double d = Math.Abs((double)g[j] - w[j]);
                    double rel = d / Math.Max(Math.Abs((double)w[j]), 1e-30);
                    maxAbs = Math.Max(maxAbs, d);
                    if (d > 1e-5) maxRel = Math.Max(maxRel, rel);
                    if (d > 1e-5 + 1e-4 * Math.Abs((double)w[j]) && issue == "") issue = $"element {j}: {g[j]} vs {w[j]} (abs {d:G3})";
                }
            }
            perOp.TryGetValue(n.Op, out var cur);
            perOp[n.Op] = (cur.N + 1, Math.Max(cur.MaxAbs, maxAbs), Math.Max(cur.MaxRel, maxRel), cur.Bad + (issue != "" ? 1 : 0));
            if (issue != "")
            {
                bad++;
                if (firstBad < 0) firstBad = i;
                if (report.Count < 25) report.Add($"  node {i} {n.Name} ({n.Op}) output {name}: {issue}");
            }
        }

        if (chained)
        {
            new GraphExecutor(model).Run(screen.Inputs, (i, n, outs) => { for (int k = 0; k < outs.Length; k++) if (n.Out[k] >= 0) Compare(i, n, k, outs[k]!); });
        }
        else
        {
            var inputSlots = new Dictionary<int, Tensor>();
            for (int i = 0; i < model.InputSlots.Length; i++) inputSlots[model.InputSlots[i]] = screen.Inputs[i];
            for (int i = 0; i < model.Nodes.Length; i++)
            {
                GNode n = model.Nodes[i];
                var ins = new Tensor?[n.In.Length];
                for (int k = 0; k < ins.Length; k++)
                {
                    int s = n.In[k];
                    if (s < 0) continue;
                    ins[k] = model.Initial[s] ?? (inputSlots.TryGetValue(s, out Tensor? t) ? t : Load(refs[model.SlotNames[s]]));
                }
                Tensor[] outs;
                try { outs = GraphExecutor.Execute(n, i, ins); }
                catch (Exception e)
                {
                    bad++;
                    if (firstBad < 0) firstBad = i;
                    if (report.Count < 25) report.Add($"  node {i} {n.Name} ({n.Op}) threw: {e.Message}");
                    continue;
                }
                for (int k = 0; k < outs.Length; k++) if (n.Out[k] >= 0) Compare(i, n, k, outs[k]);
            }
        }

        Console.WriteLine($"{ch} fixture {index}, {(chained ? "chained" : "isolated (each node fed ORT's inputs)")}: {compared} outputs compared, {bad} diverge");
        foreach (string l in report) Console.WriteLine(l);
        Console.WriteLine("per op: n, max abs, max rel (where abs>1e-5), diverging");
        foreach (var (op, v) in perOp) Console.WriteLine($"  {op,-20} {v.N,5} {v.MaxAbs,10:G3} {v.MaxRel,10:G3} {v.Bad}");
        Console.WriteLine(firstBad < 0 ? "PASS" : $"FIRST DIVERGING NODE: {firstBad} {model.Nodes[firstBad].Name} ({model.Nodes[firstBad].Op})");
        return firstBad < 0 ? 0 : 1;
    }
}
