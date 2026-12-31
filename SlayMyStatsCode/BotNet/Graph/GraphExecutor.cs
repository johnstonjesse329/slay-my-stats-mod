namespace SlayMyStats.SlayMyStatsCode.BotNet.Graph;

/// <summary>The op table: name to implementation, for exactly the 52 ops the six networks use.</summary>
public static partial class Ops
{
    public static readonly Dictionary<string, OpFn> Table = new()
    {
        ["Add"] = Arith, ["Sub"] = Arith, ["Mul"] = Arith, ["Div"] = Arith, ["Min"] = Arith, ["Max"] = Arith,
        ["Greater"] = Compare, ["GreaterOrEqual"] = Compare, ["Less"] = Compare, ["LessOrEqual"] = Compare, ["Equal"] = Compare,
        ["And"] = AndOr, ["Or"] = AndOr, ["Not"] = Not, ["BitwiseAnd"] = BitwiseAnd, ["Mod"] = Mod, ["Pow"] = Pow, ["IsNaN"] = IsNaN,
        ["Abs"] = UnaryFloat, ["Neg"] = UnaryFloat, ["Sign"] = UnaryFloat, ["Floor"] = UnaryFloat, ["Round"] = UnaryFloat, ["Log"] = UnaryFloat, ["Tanh"] = UnaryFloat,
        ["Cast"] = Cast, ["Clip"] = Clip, ["Where"] = Where,
        ["Reshape"] = Reshape, ["Unsqueeze"] = Unsqueeze, ["Squeeze"] = Squeeze, ["Shape"] = ShapeOp, ["Slice"] = Slice, ["Expand"] = Expand,
        ["Transpose"] = Transpose, ["Concat"] = Concat, ["Split"] = Split, ["Range"] = Range, ["ConstantOfShape"] = ConstantOfShape,
        ["Gather"] = Gather, ["GatherND"] = GatherND, ["GatherElements"] = GatherElements, ["ScatterND"] = ScatterND, ["ScatterElements"] = ScatterElements,
        ["TopK"] = TopK, ["CumSum"] = CumSum, ["ReduceSum"] = Reduce, ["ReduceMax"] = Reduce,
        ["Reciprocal"] = Reciprocal, ["ReduceProd"] = ReduceProd, ["ReduceMin"] = ReduceMin, ["Pad"] = Pad, ["Conv"] = Conv, ["ConvTranspose"] = ConvTranspose,
        ["BitShift"] = BitShift, ["BitwiseOr"] = BitwiseOr, ["BitwiseNot"] = BitwiseNot,
        ["MatMul"] = MatMul, ["Gemm"] = Gemm, ["LayerNormalization"] = LayerNorm, ["Softmax"] = Softmax,
    };
}

/// <summary>Runs a <see cref="GraphModel"/>: the nodes in file order, each tensor dropped right after its last reader.</summary>
public sealed class GraphExecutor(GraphModel model)
{
    public GraphModel Model { get; } = model;

    /// <summary>A new executor starts with an empty pool (the old buffers may be another model's sizes).</summary>
    public static void ResetPool() => BufferPool.Clear();

    /// <summary>Called after every node with its index, the node and its outputs.</summary>
    public delegate void NodeObserver(int index, GNode node, Tensor?[] outputs);

    /// <summary>Checks the given inputs against the graph's declared names, types and fixed dimensions, and that every symbolic dimension has one size.</summary>
    public void CheckInputs(IReadOnlyList<Tensor> inputs)
    {
        if (inputs.Count != Model.Inputs.Count) throw new InvalidDataException($"graph: {inputs.Count} inputs given, {Model.Inputs.Count} declared");
        var sym = new Dictionary<string, int>();
        for (int i = 0; i < inputs.Count; i++)
        {
            GraphIo io = Model.Inputs[i];
            Tensor t = inputs[i];
            if (t.Type != io.Type) throw new InvalidDataException($"graph: input {io.Name} is {t.Type}, declared {io.Type}");
            if (t.Rank != io.Dims.Length) throw new InvalidDataException($"graph: input {io.Name} has rank {t.Rank}, declared {io.Dims.Length}");
            for (int d = 0; d < t.Rank; d++)
            {
                if (io.Dims[d] is int fixedDim)
                {
                    if (t.Shape[d] != fixedDim) throw new InvalidDataException($"graph: input {io.Name} dimension {d} is {t.Shape[d]}, declared {fixedDim}");
                }
                else
                {
                    string s = (string)io.Dims[d];
                    if (sym.TryGetValue(s, out int prev) && prev != t.Shape[d]) throw new InvalidDataException($"graph: input {io.Name} dimension {d} is {t.Shape[d]}, but {s} was {prev}");
                    sym[s] = t.Shape[d];
                }
            }
        }
    }

    /// <summary>Peak bytes of intermediate tensors alive at once during the last <see cref="Run"/> (initializers not counted; reshaped views counted separately).</summary>
    public long LivePeakBytes { get; private set; }

    public Tensor[] Run(IReadOnlyList<Tensor> inputs, NodeObserver? observe = null)
    {
        CheckInputs(inputs);
        var values = (Tensor?[])Model.Initial.Clone();
        for (int i = 0; i < inputs.Count; i++) values[Model.InputSlots[i]] = inputs[i];
        GNode[] nodes = Model.Nodes;
        long live = 0, peak = 0;
        for (int i = 0; i < nodes.Length; i++)
        {
            GNode n = nodes[i];
            var ins = new Tensor?[n.In.Length];
            for (int k = 0; k < ins.Length; k++) ins[k] = n.In[k] < 0 ? null : values[n.In[k]];
            Tensor[] outs = Execute(n, i, ins);
            for (int k = 0; k < n.Out.Length; k++) if (n.Out[k] >= 0) { values[n.Out[k]] = outs[k]; outs[k].Lease?.Hold(); live += outs[k].Bytes; }
            if (live > peak) peak = live;
            observe?.Invoke(i, n, outs);
            foreach (int s in Model.FreeAfter[i]) {
                Tensor? dead = values[s];
                if (dead != null && Model.Initial[s] == null) { live -= dead.Bytes; dead.Lease?.Drop(); }
                values[s] = null;
            }
        }
        LivePeakBytes = peak;
        return Model.OutputSlots.Select(s => values[s]!).ToArray();
    }

    /// <summary>One node on the given inputs, with the same output checks as <see cref="Run"/>.</summary>
    public static Tensor[] Execute(GNode n, int index, Tensor?[] ins)
    {
        Tensor[] outs;
        try { outs = n.Fn(n, ins); }
        catch (Exception e) when (e is not BotNetRefusedException)
        {
            throw new InvalidOperationException($"graph: node {index} {n.Name} ({n.Op}) failed on {string.Join(" ", ins.Select(t => t?.ToString() ?? "-"))}: {e.Message}", e);
        }
        if (outs.Length != n.Out.Length) throw new InvalidOperationException($"graph: node {index} {n.Name} ({n.Op}) produced {outs.Length} outputs, expected {n.Out.Length}");
        for (int k = 0; k < outs.Length; k++)
            if (n.OutTypes[k] != null && outs[k].Type != n.OutTypes[k])
                throw new InvalidOperationException($"graph: node {index} {n.Name} ({n.Op}) produced {outs[k].Type}, expected {n.OutTypes[k]}");
        return outs;
    }
}
