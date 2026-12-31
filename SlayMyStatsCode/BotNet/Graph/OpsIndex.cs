using System.Numerics;

namespace SlayMyStats.SlayMyStatsCode.BotNet.Graph;

/// <summary>Indexing ops: Gather, GatherND, GatherElements, ScatterND, ScatterElements, TopK, CumSum and the reductions.</summary>
public static partial class Ops
{
    private static long Wrap(long i, int dim)
    {
        long v = i < 0 ? i + dim : i;
        if (v < 0 || v >= dim) throw new InvalidDataException($"index {i} out of range for a dimension of {dim}");
        return v;
    }

    private static Tensor[] Gather(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, ix = x[1]!;
        if (ix.Type != DType.Int64) throw new BotNetRefusedException("graph: Gather indices must be int64");
        int ax = Shapes.Axis(n.Int("axis", 0), a.Rank);
        var os = new List<int>();
        for (int i = 0; i < ax; i++) os.Add(a.Shape[i]);
        os.AddRange(ix.Shape);
        for (int i = ax + 1; i < a.Rank; i++) os.Add(a.Shape[i]);
        Tensor o = Tensor.Alloc(a.Type, os.ToArray());
        int es = DTypes.Size(a.Type), dim = a.Shape[ax];
        long outer = 1, inner = 1;
        for (int i = 0; i < ax; i++) outer *= a.Shape[i];
        for (int i = ax + 1; i < a.Rank; i++) inner *= a.Shape[i];
        long blk = inner * es;
        ReadOnlySpan<long> idx = ix.L;
        long w = 0;
        for (long ou = 0; ou < outer; ou++)
            for (int j = 0; j < idx.Length; j++)
            {
                long src = (ou * dim + Wrap(idx[j], dim)) * blk;
                Buffer.BlockCopy(a.Data, (int)src, o.Data, (int)w, (int)blk);
                w += blk;
            }
        return [o];
    }

    private static Tensor[] GatherND(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, ix = x[1]!;
        if (ix.Type != DType.Int64) throw new BotNetRefusedException("graph: GatherND indices must be int64");
        int k = ix.Shape[^1];
        if (k > a.Rank) throw new InvalidDataException("GatherND: index tuple longer than the data rank");
        var os = ix.Shape[..^1].Concat(a.Shape[k..]).ToArray();
        Tensor o = Tensor.Alloc(a.Type, os);
        int es = DTypes.Size(a.Type);
        int[] st = Shapes.Strides(a.Shape);
        long blk = 1;
        for (int i = k; i < a.Rank; i++) blk *= a.Shape[i];
        blk *= es;
        ReadOnlySpan<long> idx = ix.L;
        int tuples = k == 0 ? 1 : idx.Length / k;
        for (int t = 0; t < tuples; t++)
        {
            long off = 0;
            for (int d = 0; d < k; d++) off += Wrap(idx[t * k + d], a.Shape[d]) * st[d];
            Buffer.BlockCopy(a.Data, (int)(off * es), o.Data, (int)(t * blk), (int)blk);
        }
        return [o];
    }

    private static Tensor[] GatherElements(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, ix = x[1]!;
        int ax = Shapes.Axis(n.Int("axis", 0), a.Rank);
        if (ix.Rank != a.Rank) throw new InvalidDataException("GatherElements: rank mismatch");
        Tensor o = Tensor.Alloc(a.Type, ix.Shape);
        return [DTypes.Size(a.Type) switch
        {
            8 => ElemMove<long>(a, ix, o, ax, false),
            4 => ElemMove<int>(a, ix, o, ax, false),
            2 => ElemMove<short>(a, ix, o, ax, false),
            _ => ElemMove<byte>(a, ix, o, ax, false)
        }];
    }

    /// <summary>For every position of <paramref name="ix"/>: gather (out[pos] = data[pos with axis replaced]) or scatter (data[...] = updates[pos], here data is the output).</summary>
    private static Tensor ElemMove<T>(Tensor data, Tensor ix, Tensor o, int ax, bool scatter) where T : unmanaged
    {
        // gather: reads from data, writes o at pos.  scatter: o is a copy of data; reads from `data` slot (the updates) at pos, writes o[replaced].
        int r = ix.Rank;
        int[] ds = Shapes.Strides(scatter ? o.Shape : data.Shape);
        int[] dims = scatter ? o.Shape : data.Shape;
        ReadOnlySpan<long> idx = ix.L;
        var c = new int[r];
        ReadOnlySpan<T> src = data.As<T>();
        Span<T> dst = o.As<T>();
        for (int p = 0; p < idx.Length; p++)
        {
            long off = 0;
            for (int d = 0; d < r; d++) off += (d == ax ? Wrap(idx[p], dims[ax]) : c[d]) * (long)ds[d];
            if (scatter) dst[(int)off] = src[p]; else dst[p] = src[(int)off];
            for (int d = r - 1; d >= 0; d--) { if (++c[d] < ix.Shape[d]) break; c[d] = 0; }
        }
        return o;
    }

    private static Tensor[] ScatterND(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, ix = x[1]!, up = x[2]!;
        if (ix.Type != DType.Int64 || up.Type != a.Type) throw new BotNetRefusedException($"graph: ScatterND on {a}, {ix}, {up} is not implemented");
        string red = n.Str("reduction", "none");
        int k = ix.Shape[^1];
        int[] want = ix.Shape[..^1].Concat(a.Shape[k..]).ToArray();
        if (!Shapes.Same(want, up.Shape)) throw new InvalidDataException($"ScatterND: updates {up} for data {a} and indices {ix}");
        Tensor o = new(a.Type, a.Shape, (byte[])a.Data.Clone());
        int es = DTypes.Size(a.Type);
        int[] st = Shapes.Strides(a.Shape);
        int blkElems = 1;
        for (int i = k; i < a.Rank; i++) blkElems *= a.Shape[i];
        ReadOnlySpan<long> idx = ix.L;
        int tuples = k == 0 ? 1 : idx.Length / k;
        for (int t = 0; t < tuples; t++)
        {
            long off = 0;
            for (int d = 0; d < k; d++) off += Wrap(idx[t * k + d], a.Shape[d]) * st[d];
            if (red == "none")
                Buffer.BlockCopy(up.Data, t * blkElems * es, o.Data, (int)(off * es), blkElems * es);
            else if (red == "add")
            {
                switch (a.Type)
                {
                    case DType.Float: { var d = o.F.Slice((int)off, blkElems); var s = up.F.Slice(t * blkElems, blkElems); for (int i = 0; i < d.Length; i++) d[i] += s[i]; break; }
                    case DType.Int64: { var d = o.L.Slice((int)off, blkElems); var s = up.L.Slice(t * blkElems, blkElems); for (int i = 0; i < d.Length; i++) d[i] += s[i]; break; }
                    case DType.Int32: { var d = o.I.Slice((int)off, blkElems); var s = up.I.Slice(t * blkElems, blkElems); for (int i = 0; i < d.Length; i++) d[i] += s[i]; break; }
                    default: throw new BotNetRefusedException($"graph: ScatterND add on {a.Type} is not implemented");
                }
            }
            else throw new BotNetRefusedException($"graph: ScatterND reduction {red} is not implemented");
        }
        return [o];
    }

    private static Tensor[] ScatterElements(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, ix = x[1]!, up = x[2]!;
        if (ix.Type != DType.Int64 || up.Type != a.Type || !Shapes.Same(ix.Shape, up.Shape) || ix.Rank != a.Rank)
            throw new BotNetRefusedException($"graph: ScatterElements on {a}, {ix}, {up} is not implemented");
        int ax = Shapes.Axis(n.Int("axis", 0), a.Rank);
        string red = n.Str("reduction", "none");
        Tensor o = new(a.Type, a.Shape, (byte[])a.Data.Clone());
        if (red == "none")
            return [DTypes.Size(a.Type) switch
            {
                8 => ElemMove<long>(up, ix, o, ax, true),
                4 => ElemMove<int>(up, ix, o, ax, true),
                2 => ElemMove<short>(up, ix, o, ax, true),
                _ => ElemMove<byte>(up, ix, o, ax, true)
            }];
        bool isMax = red == "max";
        if (!isMax && red != "min") throw new BotNetRefusedException($"graph: ScatterElements reduction {red} is not implemented");
        int r = ix.Rank;
        int[] ds = Shapes.Strides(a.Shape);
        ReadOnlySpan<long> idx = ix.L;
        var c = new int[r];
        for (int p = 0; p < idx.Length; p++)
        {
            long off = 0;
            for (int d = 0; d < r; d++) off += (d == ax ? Wrap(idx[p], a.Shape[ax]) : c[d]) * (long)ds[d];
            int q = (int)off;
            switch (a.Type)
            {
                case DType.Float: { var d = o.F; float cur = d[q], u = up.F[p]; d[q] = isMax ? (cur < u ? u : cur) : (u < cur ? u : cur); break; }
                case DType.Int32: { var d = o.I; int cur = d[q], u = up.I[p]; d[q] = isMax ? Math.Max(cur, u) : Math.Min(cur, u); break; }
                case DType.UInt8:
                case DType.Bool: { var d = o.U; byte cur = d[q], u = up.U[p]; d[q] = isMax ? Math.Max(cur, u) : Math.Min(cur, u); break; }
                default: throw new BotNetRefusedException($"graph: ScatterElements {red} on {a.Type} is not implemented");
            }
            for (int d = r - 1; d >= 0; d--) { if (++c[d] < ix.Shape[d]) break; c[d] = 0; }
        }
        return [o];
    }

    /// <summary>TopK over the last axis of an int64 tensor, sorted. Equal values keep the lower index first (the ONNX rule), for largest and smallest alike.</summary>
    private static Tensor[] TopK(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        if (a.Type != DType.Int64) throw new BotNetRefusedException($"graph: TopK on {a.Type} is not implemented");
        long kk = x[1]!.ToLongs()[0];
        int ax = Shapes.Axis(n.Int("axis", -1), a.Rank);
        if (ax != a.Rank - 1) throw new BotNetRefusedException("graph: TopK is implemented for the last axis only");
        bool largest = n.Int("largest", 1) == 1;
        int len = a.Shape[ax];
        if (kk < 0 || kk > len) throw new InvalidDataException($"TopK: k {kk} for {len} elements");
        int k = (int)kk;
        var os = (int[])a.Shape.Clone();
        os[ax] = k;
        Tensor vals = Tensor.Alloc(DType.Int64, os), inds = Tensor.Alloc(DType.Int64, os);
        int rows = len == 0 ? 0 : a.Count / len;
        var order = new int[len];
        ReadOnlySpan<long> s = a.L;
        for (int r = 0; r < rows; r++)
        {
            ReadOnlySpan<long> row = s.Slice(r * len, len);
            for (int i = 0; i < len; i++) order[i] = i;
            long[] rowCopy = row.ToArray();
            Array.Sort(order, (p, q) =>
            {
                int c = rowCopy[p].CompareTo(rowCopy[q]);
                if (largest) c = -c;
                return c != 0 ? c : p.CompareTo(q);
            });
            for (int i = 0; i < k; i++) { vals.L[r * k + i] = rowCopy[order[i]]; inds.L[r * k + i] = order[i]; }
        }
        return [vals, inds];
    }

    private static Tensor[] CumSum(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        if ((a.Type != DType.Int64 && a.Type != DType.Float) || n.Int("exclusive", 0) != 0 || n.Int("reverse", 0) != 0)
            throw new BotNetRefusedException("graph: CumSum is implemented for int64 and float, exclusive=0, reverse=0");
        int ax = Shapes.Axis(x[1]!.ToLongs()[0], a.Rank);
        Tensor o = Tensor.Alloc(a.Type, a.Shape);
        long outer = 1, inner = 1;
        for (int i = 0; i < ax; i++) outer *= a.Shape[i];
        for (int i = ax + 1; i < a.Rank; i++) inner *= a.Shape[i];
        int dim = a.Shape[ax];
        if (a.Type == DType.Float)
        {
            ReadOnlySpan<float> fs = a.F;
            Span<float> fd = o.F;
            for (long ou = 0; ou < outer; ou++)
                for (long inn = 0; inn < inner; inn++)
                {
                    float sum = 0f;
                    for (int j = 0; j < dim; j++)
                    {
                        int q = (int)((ou * dim + j) * inner + inn);
                        sum += fs[q];
                        fd[q] = sum;
                    }
                }
            return [o];
        }
        ReadOnlySpan<long> s = a.L;
        Span<long> d = o.L;
        for (long ou = 0; ou < outer; ou++)
            for (long inn = 0; inn < inner; inn++)
            {
                long acc = 0;
                for (int j = 0; j < dim; j++)
                {
                    long p = (ou * dim + j) * inner + inn;
                    acc += s[(int)p];
                    d[(int)p] = acc;
                }
            }
        return [o];
    }

    private static Tensor ReduceT<T>(Tensor a, bool[] red, bool max) where T : unmanaged, INumber<T>, IMinMaxValue<T>
    {
        int r = a.Rank;
        var os = new List<int>();
        var ost = new int[r];
        int acc = 1;
        var kept = new List<int>();
        for (int d = 0; d < r; d++) if (!red[d]) kept.Add(d);
        for (int i = kept.Count - 1; i >= 0; i--) { ost[kept[i]] = acc; acc *= a.Shape[kept[i]]; }
        foreach (int d in kept) os.Add(a.Shape[d]);
        Tensor o = Tensor.Alloc(a.Type, os.ToArray());
        Span<T> d0 = o.As<T>();
        d0.Fill(max ? T.MinValue : T.Zero);
        ReadOnlySpan<T> s = a.As<T>();
        if (s.Length == 0) return o;
        var idx = new int[r];
        int off = 0;
        for (int p = 0; p < s.Length; p++)
        {
            d0[off] = max ? T.Max(d0[off], s[p]) : d0[off] + s[p];
            for (int k = r - 1; k >= 0; k--)
            {
                idx[k]++; off += ost[k];
                if (idx[k] < a.Shape[k]) break;
                off -= ost[k] * a.Shape[k]; idx[k] = 0;
            }
        }
        return o;
    }

    private static Tensor[] Reduce(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        bool noAxes = x.Length < 2 || x[1] == null || x[1]!.Count == 0;
        if (noAxes && n.Int("noop_with_empty_axes", 0) != 0) return [a];
        var y = (Tensor?[])x.Clone();
        Tensor r = Reduce0(new GNode { Name = n.Name, Op = n.Op, In = n.In, Out = n.Out, Attrs = new() { ["keepdims"] = 0L }, Fn = n.Fn }, y)[0];
        if (n.Int("keepdims", 1) == 0) return [r];
        var red = Axes(a, x);
        return [new Tensor(r.Type, a.Shape.Select((d, k) => red[k] ? 1 : d).ToArray(), r.Data)];
    }

    private static Tensor[] Reduce0(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        if (n.Int("keepdims", 1) != 0 || n.Int("noop_with_empty_axes", 0) != 0) throw new BotNetRefusedException($"graph: {n.Op} is implemented for keepdims=0, noop_with_empty_axes=0");
        var red = new bool[a.Rank];
        if (x.Length > 1 && x[1] != null && x[1]!.Count > 0)
            foreach (long ax in x[1]!.ToLongs()) red[Shapes.Axis(ax, a.Rank)] = true;
        else Array.Fill(red, true);
        bool max = n.Op == "ReduceMax";
        if (a.Type == DType.Float && max) return [ReduceFold(a, red, float.NegativeInfinity, MathF.Max)];
        return [(a.Type, max) switch
        {
            (DType.Float, false) => ReduceT<float>(a, red, false),
            (DType.Int64, _) => ReduceT<long>(a, red, max),
            _ => throw new BotNetRefusedException($"graph: {n.Op} on {a.Type} is not implemented")
        }];
    }
}
