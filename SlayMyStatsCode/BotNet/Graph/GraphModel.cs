using System.Globalization;
using System.Text.Json;

namespace SlayMyStats.SlayMyStatsCode.BotNet.Graph;

/// <summary>One op of the graph, resolved: tensor slots for its inputs and outputs (-1 = optional slot left empty) and the function that runs it.</summary>
public sealed class GNode
{
    public required string Name { get; init; }
    public required string Op { get; init; }
    public required int[] In { get; init; }
    public required int[] Out { get; init; }
    public required Dictionary<string, object> Attrs { get; init; }
    public OpFn Fn { get; set; } = null!;
    public DType?[] OutTypes { get; set; } = [];

    public long Int(string k, long def) => Attrs.TryGetValue(k, out object? v) ? (long)v : def;
    public float Float(string k, float def) => Attrs.TryGetValue(k, out object? v) ? (float)v : def;
    public string Str(string k, string def) => Attrs.TryGetValue(k, out object? v) ? (string)v : def;
    public long[]? Ints(string k) => Attrs.TryGetValue(k, out object? v) ? (long[])v : null;
    public Tensor? TensorAttr(string k) => Attrs.TryGetValue(k, out object? v) ? (Tensor)v : null;
}

public delegate Tensor[] OpFn(GNode node, Tensor?[] inputs);

public sealed record GraphIo(string Name, DType Type, object[] Dims);   // dims: int (fixed) or string (symbol)

/// <summary>
/// A converted ONNX graph (graph.json + weights.bin, written by spirenet's convert.py), loaded for the plain-C# executor. The loader checks every
/// initializer (dtype, shape, offset, length), the topological order, the op / dtype signature / attribute values of every node against
/// <see cref="GraphSupport"/>, and refuses with a <see cref="BotNetRefusedException"/> naming the first thing it cannot run; it never guesses.
/// </summary>
public sealed class GraphModel
{
    public const string Format = "smst-graph-1";

    public IReadOnlyList<GraphIo> Inputs { get; private set; } = [];
    public IReadOnlyList<GraphIo> Outputs { get; private set; } = [];
    public GNode[] Nodes { get; private set; } = [];
    public string[] SlotNames { get; private set; } = [];
    /// <summary>The initializer tensors by slot (null for every other slot).</summary>
    public Tensor?[] Initial { get; private set; } = [];
    public int[] InputSlots { get; private set; } = [];
    public int[] OutputSlots { get; private set; } = [];
    /// <summary>Per node: the slots whose last reader it is (dropped right after it ran).</summary>
    public int[][] FreeAfter { get; private set; } = [];
    public string WeightsSha256 { get; private set; } = "";
    /// <summary>Rank of intermediate tensors the exporter declared (value_info), by name; scalars are rank 0.</summary>
    public IReadOnlyDictionary<string, int> DeclaredRanks { get; private set; } = new Dictionary<string, int>();

    private GraphModel() { }

    public static GraphModel Load(string graphJsonPath, string weightsPath)
    {
        byte[] json = File.ReadAllBytes(graphJsonPath);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (Str(root, "format") != Format) throw new BotNetRefusedException($"graph: format {Str(root, "format")} is not {Format}");
        foreach (JsonElement o in root.GetProperty("opsets").EnumerateArray())
            if (Str(o, "domain") is not ("" or "ai.onnx") || o.GetProperty("version").GetInt32() != 18)
                throw new BotNetRefusedException($"graph: operator set {Str(o, "domain")} {o.GetProperty("version")} is not implemented (ai.onnx 18 only)");

        var m = new GraphModel();
        var slots = new Dictionary<string, int>();
        var names = new List<string>();
        var types = new Dictionary<string, DType>();
        int Slot(string name)
        {
            if (!slots.TryGetValue(name, out int s)) { s = names.Count; slots[name] = s; names.Add(name); }
            return s;
        }

        var inputs = new List<GraphIo>();
        foreach (JsonElement e in root.GetProperty("inputs").EnumerateArray())
        {
            GraphIo io = ReadIo(e);
            inputs.Add(io);
            types[io.Name] = io.Type;
            Slot(io.Name);
        }
        m.Inputs = inputs;
        m.InputSlots = inputs.Select(i => slots[i.Name]).ToArray();

        // initializers, read straight from weights.bin
        var inits = new List<(int Slot, Tensor T)>();
        using (FileStream f = File.OpenRead(weightsPath))
        {
            long want = root.GetProperty("weights_bytes").GetInt64();
            if (f.Length != want) throw new BotNetRefusedException($"graph: weights.bin has {f.Length} bytes, graph.json says {want}");
            foreach (JsonElement e in root.GetProperty("initializers").EnumerateArray())
            {
                string name = Str(e, "name");
                DType dt = DTypes.Parse(Str(e, "dtype"));
                int[] shape = e.GetProperty("shape").EnumerateArray().Select(d => d.GetInt32()).ToArray();
                long off = e.GetProperty("offset").GetInt64(), len = e.GetProperty("length").GetInt64();
                if (slots.ContainsKey(name)) throw new BotNetRefusedException($"graph: {name} is defined twice");
                if (len != (long)Shapes.Count(shape) * DTypes.Size(dt)) throw new BotNetRefusedException($"graph: initializer {name}: {len} bytes for {DTypes.Name(dt)}{Shapes.Text(shape)}");
                if (off < 0 || off + len > want) throw new BotNetRefusedException($"graph: initializer {name} lies outside weights.bin");
                var data = new byte[len];
                f.Position = off;
                f.ReadExactly(data);
                int s = Slot(name);
                types[name] = dt;
                inits.Add((s, new Tensor(dt, shape, data)));
            }
        }

        var valueInfo = new Dictionary<string, DType>();
        var ranks = new Dictionary<string, int>();
        foreach (JsonElement e in root.GetProperty("value_info").EnumerateArray())
        {
            valueInfo[Str(e, "name")] = DTypes.Parse(Str(e, "dtype"));
            if (e.GetProperty("dims").ValueKind == JsonValueKind.Array) ranks[Str(e, "name")] = e.GetProperty("dims").GetArrayLength();
        }
        m.DeclaredRanks = ranks;

        var nodes = new List<GNode>();
        int idx = 0;
        foreach (JsonElement e in root.GetProperty("nodes").EnumerateArray())
        {
            string op = Str(e, "op"), nodeName = Str(e, "name");
            string where = $"node {idx} {nodeName} ({op})";
            if (Str(e, "domain") != "") throw new BotNetRefusedException($"graph: {where}: operator domain '{Str(e, "domain")}' is not implemented");
            if (!Ops.Table.TryGetValue(op, out OpFn? fn) || !GraphSupport.Signatures.ContainsKey(op)) throw new BotNetRefusedException($"graph: {where}: op {op} is not implemented");
            var attrs = new Dictionary<string, object>();
            foreach (JsonProperty p in e.GetProperty("attrs").EnumerateObject())
            {
                (object val, string canon) = ReadAttr(p.Value, where, p.Name);
                if (!GraphSupport.Attributes.TryGetValue(op, out var allowed) || !allowed.TryGetValue(p.Name, out string[]? ok) || !ok.Contains(canon))
                    throw new BotNetRefusedException($"graph: {where}: attribute {p.Name}={canon} is not implemented");
                attrs[p.Name] = val;
            }
            if (GraphSupport.Attributes.TryGetValue(op, out var allAttrs))
                foreach (var (k, ok) in allAttrs)
                    if (!attrs.ContainsKey(k) && !ok.Contains("-")) throw new BotNetRefusedException($"graph: {where}: attribute {k} is required");

            string[] inNames = e.GetProperty("inputs").EnumerateArray().Select(x => x.GetString()!).ToArray();
            string[] outNames = e.GetProperty("outputs").EnumerateArray().Select(x => x.GetString()!).ToArray();
            var inSlots = new int[inNames.Length];
            var inTypes = new string[inNames.Length];
            for (int i = 0; i < inNames.Length; i++)
            {
                if (inNames[i] == "") { inSlots[i] = -1; inTypes[i] = "-"; continue; }
                if (!types.TryGetValue(inNames[i], out DType t)) throw new BotNetRefusedException($"graph: {where}: input {inNames[i]} is not defined before it is used");
                inSlots[i] = slots[inNames[i]];
                inTypes[i] = DTypes.Name(t);
            }
            var node = new GNode { Name = nodeName, Op = op, In = inSlots, Out = new int[outNames.Length], Attrs = attrs, Fn = fn };
            DType?[] outTypes = InferOutputs(node, inTypes.Select(t => t == "-" ? (DType?)null : DTypes.Parse(t)).ToArray(), where);
            string sig = string.Join(",", inTypes) + ">" + string.Join(",", outTypes.Select(t => t == null ? "-" : DTypes.Name(t.Value)));
            if (!GraphSupport.Signatures[op].Contains(sig)) throw new BotNetRefusedException($"graph: {where}: types {sig} are not implemented");
            node.OutTypes = outTypes;
            for (int i = 0; i < outNames.Length; i++)
            {
                if (outNames[i] == "") { node.Out[i] = -1; continue; }
                if (slots.ContainsKey(outNames[i])) throw new BotNetRefusedException($"graph: {where}: output {outNames[i]} is defined twice");
                node.Out[i] = Slot(outNames[i]);
                DType ot = outTypes[i] ?? throw new BotNetRefusedException($"graph: {where}: output {i} has no type");
                types[outNames[i]] = ot;
                if (valueInfo.TryGetValue(outNames[i], out DType vi) && vi != ot)
                    throw new BotNetRefusedException($"graph: {where}: output {outNames[i]} is {DTypes.Name(ot)} here but {DTypes.Name(vi)} in the graph's value_info");
            }
            nodes.Add(node);
            idx++;
        }

        var outputs = new List<GraphIo>();
        foreach (JsonElement e in root.GetProperty("outputs").EnumerateArray())
        {
            GraphIo io = ReadIo(e);
            if (!slots.TryGetValue(io.Name, out _) || types[io.Name] != io.Type) throw new BotNetRefusedException($"graph: output {io.Name} is not produced with its declared type");
            outputs.Add(io);
        }
        m.Outputs = outputs;
        m.OutputSlots = outputs.Select(o => slots[o.Name]).ToArray();
        m.Nodes = nodes.ToArray();
        m.SlotNames = names.ToArray();
        m.Initial = new Tensor?[names.Count];
        foreach (var (s, t) in inits) m.Initial[s] = t;
        m.WeightsSha256 = Str(root, "weights_sha256");

        // free each tensor after its last reader (never initializers or graph outputs)
        var last = new int[names.Count];
        Array.Fill(last, -1);
        for (int i = 0; i < m.Nodes.Length; i++) foreach (int s in m.Nodes[i].In) if (s >= 0) last[s] = i;
        var keep = new HashSet<int>(m.OutputSlots);
        foreach (var (s, _) in inits) keep.Add(s);
        var free = new List<int>[m.Nodes.Length];
        for (int i = 0; i < free.Length; i++) free[i] = [];
        for (int s = 0; s < last.Length; s++) if (last[s] >= 0 && !keep.Contains(s)) free[last[s]].Add(s);
        m.FreeAfter = free.Select(l => l.ToArray()).ToArray();
        return m;
    }

    private static string Str(JsonElement e, string k) => e.GetProperty(k).GetString()!;

    private static GraphIo ReadIo(JsonElement e) =>
        new(Str(e, "name"), DTypes.Parse(Str(e, "dtype")),
            e.GetProperty("dims").EnumerateArray().Select(d => d.ValueKind == JsonValueKind.String ? (object)d.GetString()! : d.GetInt32()).ToArray());

    private static string Hex(float f) => BitConverter.SingleToUInt32Bits(f).ToString("x8", CultureInfo.InvariantCulture);

    private static (object Value, string Canon) ReadAttr(JsonElement a, string where, string name)
    {
        string t = Str(a, "t");
        JsonElement v = a.GetProperty("v");
        switch (t)
        {
            case "INT": { long i = v.GetInt64(); return (i, i.ToString(CultureInfo.InvariantCulture)); }
            case "FLOAT": { float f = (float)v.GetDouble(); return (f, "f" + Hex(f)); }
            case "STRING": { string s = v.GetString()!; return (s, "s" + s); }
            case "INTS": { long[] l = v.EnumerateArray().Select(x => x.GetInt64()).ToArray(); return (l, "[" + string.Join(",", l) + "]"); }
            case "FLOATS": { float[] l = v.EnumerateArray().Select(x => (float)x.GetDouble()).ToArray(); return (l, "f[" + string.Join(",", l.Select(Hex)) + "]"); }
            case "TENSOR":
            {
                DType dt = DTypes.Parse(Str(v, "dtype"));
                int[] dims = v.GetProperty("dims").EnumerateArray().Select(d => d.GetInt32()).ToArray();
                byte[] data = Convert.FromBase64String(Str(v, "data_b64"));
                var tensor = new Tensor(dt, dims, data);
                return (tensor, $"t:{DTypes.Name(dt)}:{string.Join("x", dims)}:{Convert.ToHexString(data).ToLowerInvariant()}");
            }
            default: throw new BotNetRefusedException($"graph: {where}: attribute {name} of type {t} is not implemented");
        }
    }

    /// <summary>The element types a node produces, from its op and input types.</summary>
    private static DType?[] InferOutputs(GNode n, DType?[] ins, string where)
    {
        DType? x = ins.Length > 0 ? ins[0] : null;
        switch (n.Op)
        {
            case "Cast": return [DTypes.FromOnnx(n.Int("to", 0))];
            case "Shape": return [DType.Int64];
            case "Equal": case "Greater": case "GreaterOrEqual": case "Less": case "LessOrEqual": case "IsNaN": case "And": case "Or": case "Not":
                return [DType.Bool];
            case "ConstantOfShape": return [n.TensorAttr("value")?.Type ?? DType.Float];
            case "Where": return [ins[1]];
            case "TopK": return [x, DType.Int64];
            case "Split": return Enumerable.Repeat(x, n.Out.Length).ToArray();
            default: return [x];
        }
    }
}
