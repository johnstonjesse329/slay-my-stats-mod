namespace SlayMyStats.SlayMyStatsCode.BotNet.Graph;

// The ops spirenet v2.2 adds to the graphs (no SIMD). GraphSupport limits them to the types and attribute values the graphs use.
public static partial class Ops
{
    private static Tensor ReduceFold(Tensor a, bool[] red, float seed, Func<float, float, float> f)
    {
        var os = new List<int>();
        for (int k = 0; k < a.Rank; k++) if (!red[k]) os.Add(a.Shape[k]);
        Tensor o = Tensor.Alloc(DType.Float, os.ToArray());
        o.F.Fill(seed);
        for (int p = 0; p < a.Count; p++)
        {
            int rem = p, mul = 1, oi = 0;
            for (int k = a.Rank - 1; k >= 0; k--)
            {
                int c = rem % a.Shape[k]; rem /= a.Shape[k];
                if (!red[k]) { oi += c * mul; mul *= a.Shape[k]; }
            }
            o.F[oi] = f(o.F[oi], a.F[p]);
        }
        return o;
    }

    private static bool[] Axes(Tensor a, Tensor?[] x)
    {
        var red = new bool[a.Rank];
        if (x.Length > 1 && x[1] != null && x[1]!.Count > 0) foreach (long ax in x[1]!.ToLongs()) red[Shapes.Axis(ax, a.Rank)] = true;
        else Array.Fill(red, true);
        return red;
    }

    private static Tensor[] ReduceMin(GNode n, Tensor?[] x)
    {
        Tensor r = ReduceMinDropped(n, x)[0];
        if (n.Int("keepdims", 1) == 0) return [r];
        var kept = Axes(x[0]!, x);
        return [new Tensor(r.Type, x[0]!.Shape.Select((d, k) => kept[k] ? 1 : d).ToArray(), r.Data)];
    }

    private static Tensor[] ReduceMinDropped(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        if (a.Type == DType.Float) return [ReduceFold(a, Axes(a, x), float.PositiveInfinity, MathF.Min)];
        if (a.Type != DType.Int64) throw new InvalidDataException($"ReduceMin {a}");
        var red = Axes(a, x);
        var os = new List<int>();
        for (int k = 0; k < a.Rank; k++) if (!red[k]) os.Add(a.Shape[k]);
        Tensor o = Tensor.Alloc(DType.Int64, os.ToArray());
        o.L.Fill(long.MaxValue);
        for (int p = 0; p < a.Count; p++)
        {
            int rem = p, mul = 1, oi = 0;
            for (int k = a.Rank - 1; k >= 0; k--)
            {
                int c = rem % a.Shape[k]; rem /= a.Shape[k];
                if (!red[k]) { oi += c * mul; mul *= a.Shape[k]; }
            }
            o.L[oi] = Math.Min(o.L[oi], a.L[p]);
        }
        return [o];
    }
    private static Tensor[] ReduceProd(GNode n, Tensor?[] x) => [ReduceFold(x[0]!, Axes(x[0]!, x), 1f, (p, v) => p * v)];

    private static Tensor[] Reciprocal(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, o = Tensor.Alloc(DType.Float, a.Shape);
        for (int i = 0; i < a.Count; i++) o.F[i] = 1f / a.F[i];
        return [o];
    }

    private static Tensor[] BitShift(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, b = x[1]!, o = Tensor.Alloc(a.Type, a.Shape);
        if ((a.Type != DType.UInt32 && a.Type != DType.UInt64) || b.Type != a.Type || b.Count != 1) throw new InvalidDataException($"BitShift {a} {b}");
        if (a.Type == DType.UInt32) for (int i = 0; i < a.Count; i++) o.I[i] = unchecked((int)((uint)a.I[i] << b.I[0]));
        else for (int i = 0; i < a.Count; i++) o.L[i] = unchecked(a.L[i] << (int)b.L[0]);
        return [o];
    }

    private static Tensor[] BitwiseOr(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, b = x[1]!, o = Tensor.Alloc(a.Type, a.Shape);
        if ((a.Type != DType.Int32 && a.Type != DType.Int64) || b.Type != a.Type || !Shapes.Same(a.Shape, b.Shape))
            throw new InvalidDataException($"BitwiseOr {a} {b}");
        if (a.Type == DType.Int32) for (int i = 0; i < a.Count; i++) o.I[i] = a.I[i] | b.I[i];
        else for (int i = 0; i < a.Count; i++) o.L[i] = a.L[i] | b.L[i];
        return [o];
    }

    private static Tensor[] BitwiseNot(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, o = Tensor.Alloc(a.Type, a.Shape);
        if (a.Type != DType.Int64) throw new InvalidDataException($"BitwiseNot {a}");
        for (int i = 0; i < a.Count; i++) o.L[i] = ~a.L[i];
        return [o];
    }

    private static Tensor[] Pad(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        long[] pads = x[1]!.ToLongs().ToArray();
        float fill = x.Length > 2 && x[2] != null ? x[2]!.F[0] : 0f;
        int r = a.Rank;
        if (a.Type != DType.Float || pads.Length != 2 * r || pads.Any(p => p < 0)) throw new InvalidDataException($"Pad {a}");
        var os = new int[r];
        for (int k = 0; k < r; k++) os[k] = a.Shape[k] + (int)pads[k] + (int)pads[r + k];
        Tensor o = Tensor.Alloc(DType.Float, os);
        o.F.Fill(fill);
        for (int p = 0; p < a.Count; p++)
        {
            int rem = p, mul = 1, oi = 0;
            for (int k = r - 1; k >= 0; k--)
            {
                int c = rem % a.Shape[k]; rem /= a.Shape[k];
                oi += (c + (int)pads[k]) * mul; mul *= os[k];
            }
            o.F[oi] = a.F[p];
        }
        return [o];
    }

    private static Tensor[] Conv(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, w = x[1]!;
        int group = (int)n.Int("group", 1);
        int[] pads = n.Attrs.TryGetValue("pads", out var pv) ? ((IEnumerable<long>)pv).Select(v => (int)v).ToArray() : [0, 0, 0, 0];
        int N = a.Shape[0], C = a.Shape[1], H = a.Shape[2], W = a.Shape[3], M = w.Shape[0], cg = w.Shape[1], kh = w.Shape[2], kw = w.Shape[3];
        int oh = H + pads[0] + pads[2] - kh + 1, ow = W + pads[1] + pads[3] - kw + 1;
        if (cg * group != C || x.Length > 2) throw new InvalidDataException($"Conv {a} {w}");
        Tensor o = Tensor.Alloc(DType.Float, [N, M, oh, ow]);
        ReadOnlySpan<float> s = a.F, k = w.F;
        Span<float> d = o.F;
        for (int nn = 0; nn < N; nn++)
        for (int m = 0; m < M; m++)
        {
            int first = m / (M / group) * cg;
            for (int y = 0; y < oh; y++)
            for (int z = 0; z < ow; z++)
            {
                float sum = 0f;
                for (int c = 0; c < cg; c++)
                for (int i = 0; i < kh; i++)
                {
                    int yy = y + i - pads[0]; if (yy < 0 || yy >= H) continue;
                    for (int j = 0; j < kw; j++)
                    {
                        int zz = z + j - pads[1]; if (zz < 0 || zz >= W) continue;
                        sum += s[((nn * C + first + c) * H + yy) * W + zz] * k[((m * cg + c) * kh + i) * kw + j];
                    }
                }
                d[((nn * M + m) * oh + y) * ow + z] = sum;
            }
        }
        return [o];
    }

    private static Tensor[] ConvTranspose(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, w = x[1]!;
        int N = a.Shape[0], C = a.Shape[1], H = a.Shape[2], W = a.Shape[3], M = w.Shape[1], kh = w.Shape[2], kw = w.Shape[3];
        int oh = H + kh - 1, ow = W + kw - 1;
        if (w.Shape[0] != C || x.Length > 2) throw new InvalidDataException($"ConvTranspose {a} {w}");
        Tensor o = Tensor.Alloc(DType.Float, [N, M, oh, ow]);
        ReadOnlySpan<float> s = a.F, k = w.F;
        Span<float> d = o.F;
        for (int nn = 0; nn < N; nn++)
        for (int c = 0; c < C; c++)
        for (int y = 0; y < H; y++)
        for (int z = 0; z < W; z++)
        {
            float v = s[((nn * C + c) * H + y) * W + z];
            for (int m = 0; m < M; m++)
            for (int i = 0; i < kh; i++)
            for (int j = 0; j < kw; j++)
                d[((nn * M + m) * oh + y + i) * ow + z + j] += v * k[((c * M + m) * kh + i) * kw + j];
        }
        return [o];
    }
}
