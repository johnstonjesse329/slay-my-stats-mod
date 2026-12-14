using System.Numerics;
using System.Runtime.InteropServices;

namespace SlayMyStats.SlayMyStatsCode.BotNet.Graph;

/// <summary>The float heavy lifters: MatMul, Gemm (Vector&lt;float&gt; kernels, optionally spread over a few threads), LayerNormalization, Softmax.</summary>
public static partial class Ops
{
    /// <summary>How many threads one MatMul / Gemm may use (1 = serial). Set by the engine; results do not depend on it (every output element is summed in the same order).</summary>
    public static int MaxDegree = 1;

    private static readonly bool UseFma = System.Runtime.Intrinsics.X86.Fma.IsSupported || System.Runtime.Intrinsics.Arm.AdvSimd.IsSupported;
    private const long ParallelFlops = 400_000;   // multiply-adds below which one thread is faster

    private static Vector<float> Mad(Vector<float> a, Vector<float> b, Vector<float> c) => UseFma ? Vector.FusedMultiplyAdd(a, b, c) : a * b + c;

    private static void ForRange(int count, int block, long work, Action<int, int> body)
    {
        if (MaxDegree <= 1 || work < ParallelFlops || count <= block)
        {
            body(0, count);
            return;
        }
        int blocks = (count + block - 1) / block;
        Parallel.For(0, blocks, new ParallelOptions { MaxDegreeOfParallelism = MaxDegree }, b => body(b * block, Math.Min(count, (b + 1) * block)));
    }

    /// <summary>C[:, j0..j1] = A[:, :K] * B[:K, j0..j1] (row-major, no transposes). Each element is a fused multiply-add chain over k in order.
    /// Panel by panel (2 vectors wide) so the panel of B stays in the cache while every row passes over it; register tile of 4 rows x 2 vectors.</summary>
    private static void GemmNN(ReadOnlySpan<float> a, ReadOnlySpan<float> b, Span<float> c, int M, int K, int N, int j0, int j1)
    {
        int W = Vector<float>.Count;
        ref float rb = ref MemoryMarshal.GetReference(b);
        ref float ra = ref MemoryMarshal.GetReference(a);
        ref float rc = ref MemoryMarshal.GetReference(c);
        int j = j0;
        for (; j + 2 * W <= j1; j += 2 * W)
        {
            int i = 0;
            for (; i + 4 <= M; i += 4)
            {
                Vector<float> c00 = Vector<float>.Zero, c01 = c00, c10 = c00, c11 = c00, c20 = c00, c21 = c00, c30 = c00, c31 = c00;
                int a0 = i * K, a1 = a0 + K, a2 = a1 + K, a3 = a2 + K;
                for (int k = 0; k < K; k++)
                {
                    nuint o = (nuint)(k * N + j);
                    Vector<float> b0 = Vector.LoadUnsafe(ref rb, o), b1 = Vector.LoadUnsafe(ref rb, o + (nuint)W);
                    var x0 = new Vector<float>(Unsafe_Get(ref ra, a0 + k));
                    c00 = Mad(x0, b0, c00); c01 = Mad(x0, b1, c01);
                    var x1 = new Vector<float>(Unsafe_Get(ref ra, a1 + k));
                    c10 = Mad(x1, b0, c10); c11 = Mad(x1, b1, c11);
                    var x2 = new Vector<float>(Unsafe_Get(ref ra, a2 + k));
                    c20 = Mad(x2, b0, c20); c21 = Mad(x2, b1, c21);
                    var x3 = new Vector<float>(Unsafe_Get(ref ra, a3 + k));
                    c30 = Mad(x3, b0, c30); c31 = Mad(x3, b1, c31);
                }
                c00.StoreUnsafe(ref rc, (nuint)(i * N + j)); c01.StoreUnsafe(ref rc, (nuint)(i * N + j + W));
                c10.StoreUnsafe(ref rc, (nuint)((i + 1) * N + j)); c11.StoreUnsafe(ref rc, (nuint)((i + 1) * N + j + W));
                c20.StoreUnsafe(ref rc, (nuint)((i + 2) * N + j)); c21.StoreUnsafe(ref rc, (nuint)((i + 2) * N + j + W));
                c30.StoreUnsafe(ref rc, (nuint)((i + 3) * N + j)); c31.StoreUnsafe(ref rc, (nuint)((i + 3) * N + j + W));
            }
            GemmNNEdge(a, b, c, i, M, j, j + 2 * W, K, N);
        }
        GemmNNEdge(a, b, c, 0, M, j, j1, K, N);
    }

    /// <summary>Rows i0..i1, columns j0..j1, one row and one vector at a time, then single columns.</summary>
    private static void GemmNNEdge(ReadOnlySpan<float> a, ReadOnlySpan<float> b, Span<float> c, int i0, int i1, int j0, int j1, int K, int N)
    {
        if (j0 >= j1) return;
        int W = Vector<float>.Count;
        ref float rb = ref MemoryMarshal.GetReference(b);
        for (int i = i0; i < i1; i++)
        {
            ref float ra = ref MemoryMarshal.GetReference(a.Slice(i * K, K));
            ref float rc = ref MemoryMarshal.GetReference(c.Slice(i * N, N));
            int j = j0;
            for (; j + W <= j1; j += W)
            {
                Vector<float> c0 = Vector<float>.Zero;
                for (int k = 0; k < K; k++)
                    c0 = Mad(new Vector<float>(Unsafe_Get(ref ra, k)), Vector.LoadUnsafe(ref rb, (nuint)(k * N + j)), c0);
                c0.StoreUnsafe(ref rc, (nuint)j);
            }
            for (; j < j1; j++)
            {
                float acc = 0;
                for (int k = 0; k < K; k++) acc = UseFma ? MathF.FusedMultiplyAdd(Unsafe_Get(ref ra, k), b[k * N + j], acc) : acc + Unsafe_Get(ref ra, k) * b[k * N + j];
                c[i * N + j] = acc;
            }
        }
    }

    private static float Unsafe_Get(ref float r, int i) => System.Runtime.CompilerServices.Unsafe.Add(ref r, i);

    private static Tensor[] MatMul(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, b = x[1]!;
        if (a.Type != DType.Float || b.Type != DType.Float || a.Rank < 2 || b.Rank < 2) throw new BotNetRefusedException($"graph: MatMul on {a} and {b} is not implemented");
        int M = a.Shape[^2], K = a.Shape[^1], N = b.Shape[^1];
        if (b.Shape[^2] != K) throw new InvalidDataException($"MatMul: {a} with {b}");
        int[] ba = a.Shape[..^2], bb = b.Shape[..^2];
        int[] bs = Shapes.Broadcast(ba, bb);
        int[] os = bs.Concat([M, N]).ToArray();
        Tensor o = Tensor.Alloc(DType.Float, os);
        int batches = Shapes.Count(bs);
        // element offset of each operand's batch matrix
        int[] sa = Shapes.BroadcastStrides(ba, bs), sb = Shapes.BroadcastStrides(bb, bs);
        var idx = new int[bs.Length];
        int offA = 0, offB = 0;
        for (int t = 0; t < batches; t++)
        {
            int oa = offA * M * K, ob = offB * K * N, oc = t * M * N;
            int panel = 2 * Vector<float>.Count;
            ForRange((N + panel - 1) / panel, 4, (long)M * K * N, (p0, p1) =>
                GemmNN(a.F.Slice(oa, M * K), b.F.Slice(ob, K * N), o.F.Slice(oc, M * N), M, K, N, p0 * panel, Math.Min(N, p1 * panel)));
            for (int d = bs.Length - 1; d >= 0; d--)
            {
                idx[d]++; offA += sa[d]; offB += sb[d];
                if (idx[d] < bs[d]) break;
                offA -= sa[d] * bs[d]; offB -= sb[d] * bs[d]; idx[d] = 0;
            }
        }
        return [o];
    }

    /// <summary>Y[m, n0..n1] = A[m, :] . B[n, :] + C (B holds one output unit per row, ONNX transB=1). Register tile of 2 rows x 4 units.</summary>
    private static void GemmNT(ReadOnlySpan<float> a, ReadOnlySpan<float> b, ReadOnlySpan<float> c, int cm, int cn, Span<float> y,
        int m0, int m1, int n0, int n1, int K, int N)
    {
        int W = Vector<float>.Count;
        ref float rb = ref MemoryMarshal.GetReference(b);
        ref float ra = ref MemoryMarshal.GetReference(a);
        int m = m0;
        for (; m + 2 <= m1; m += 2)
        {
            int n = n0;
            for (; n + 4 <= n1; n += 4)
            {
                Vector<float> s00 = Vector<float>.Zero, s01 = s00, s02 = s00, s03 = s00, s10 = s00, s11 = s00, s12 = s00, s13 = s00;
                int ma = m * K, mb = ma + K;
                int k = 0;
                for (; k + W <= K; k += W)
                {
                    Vector<float> a0 = Vector.LoadUnsafe(ref ra, (nuint)(ma + k)), a1 = Vector.LoadUnsafe(ref ra, (nuint)(mb + k));
                    Vector<float> b0 = Vector.LoadUnsafe(ref rb, (nuint)(n * K + k));
                    s00 = Mad(a0, b0, s00); s10 = Mad(a1, b0, s10);
                    b0 = Vector.LoadUnsafe(ref rb, (nuint)((n + 1) * K + k));
                    s01 = Mad(a0, b0, s01); s11 = Mad(a1, b0, s11);
                    b0 = Vector.LoadUnsafe(ref rb, (nuint)((n + 2) * K + k));
                    s02 = Mad(a0, b0, s02); s12 = Mad(a1, b0, s12);
                    b0 = Vector.LoadUnsafe(ref rb, (nuint)((n + 3) * K + k));
                    s03 = Mad(a0, b0, s03); s13 = Mad(a1, b0, s13);
                }
                float t00 = Vector.Sum(s00), t01 = Vector.Sum(s01), t02 = Vector.Sum(s02), t03 = Vector.Sum(s03);
                float t10 = Vector.Sum(s10), t11 = Vector.Sum(s11), t12 = Vector.Sum(s12), t13 = Vector.Sum(s13);
                for (; k < K; k++)
                {
                    float x0 = Unsafe_Get(ref ra, ma + k), x1 = Unsafe_Get(ref ra, mb + k);
                    float w0 = b[n * K + k], w1 = b[(n + 1) * K + k], w2 = b[(n + 2) * K + k], w3 = b[(n + 3) * K + k];
                    t00 += x0 * w0; t01 += x0 * w1; t02 += x0 * w2; t03 += x0 * w3;
                    t10 += x1 * w0; t11 += x1 * w1; t12 += x1 * w2; t13 += x1 * w3;
                }
                y[m * N + n] = t00 + Bias(c, cm, cn, m, n); y[m * N + n + 1] = t01 + Bias(c, cm, cn, m, n + 1);
                y[m * N + n + 2] = t02 + Bias(c, cm, cn, m, n + 2); y[m * N + n + 3] = t03 + Bias(c, cm, cn, m, n + 3);
                y[(m + 1) * N + n] = t10 + Bias(c, cm, cn, m + 1, n); y[(m + 1) * N + n + 1] = t11 + Bias(c, cm, cn, m + 1, n + 1);
                y[(m + 1) * N + n + 2] = t12 + Bias(c, cm, cn, m + 1, n + 2); y[(m + 1) * N + n + 3] = t13 + Bias(c, cm, cn, m + 1, n + 3);
            }
            GemmNTEdge(a, b, c, cm, cn, y, m, m + 2, n, n1, K, N);
        }
        GemmNTEdge(a, b, c, cm, cn, y, m, m1, n0, n1, K, N);
    }

    private static void GemmNTEdge(ReadOnlySpan<float> a, ReadOnlySpan<float> b, ReadOnlySpan<float> c, int cm, int cn, Span<float> y,
        int m0, int m1, int n0, int n1, int K, int N)
    {
        int W = Vector<float>.Count;
        ref float rb = ref MemoryMarshal.GetReference(b);
        for (int m = m0; m < m1; m++)
        {
            ref float ra = ref MemoryMarshal.GetReference(a.Slice(m * K, K));
            for (int n = n0; n < n1; n++)
            {
                Vector<float> s0 = Vector<float>.Zero;
                int k = 0;
                for (; k + W <= K; k += W) s0 = Mad(Vector.LoadUnsafe(ref ra, (nuint)k), Vector.LoadUnsafe(ref rb, (nuint)(n * K + k)), s0);
                float t0 = Vector.Sum(s0);
                for (; k < K; k++) t0 += Unsafe_Get(ref ra, k) * b[n * K + k];
                y[m * N + n] = t0 + Bias(c, cm, cn, m, n);
            }
        }
    }

    private static float Bias(ReadOnlySpan<float> c, int cm, int cn, int m, int n) =>
        c.Length == 0 ? 0f : c[(cm == 1 ? 0 : m) * cn + (cn == 1 ? 0 : n)];

    private static Tensor[] Gemm(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, b = x[1]!;
        Tensor? c = x.Length > 2 ? x[2] : null;
        if (a.Type != DType.Float || b.Type != DType.Float || a.Rank != 2 || b.Rank != 2) throw new BotNetRefusedException($"graph: Gemm on {a} and {b} is not implemented");
        int M = a.Shape[0], K = a.Shape[1], N = b.Shape[0];
        if (b.Shape[1] != K) throw new InvalidDataException($"Gemm: {a} with {b} (transB=1)");
        int cm = 0, cn = 0;
        if (c != null)
        {
            if (c.Type != DType.Float) throw new InvalidDataException("Gemm: C must be float");
            if (c.Rank == 1) { cm = 1; cn = c.Shape[0]; }
            else if (c.Rank == 2) { cm = c.Shape[0]; cn = c.Shape[1]; }
            else throw new InvalidDataException("Gemm: C rank");
            if ((cm != 1 && cm != M) || (cn != 1 && cn != N)) throw new InvalidDataException($"Gemm: C {c} for {M}x{N}");
        }
        Tensor o = Tensor.Alloc(DType.Float, [M, N]);
        long work = (long)M * K * N;
        Tensor? cc = c;
        if (M >= 8) ForRange(M, 16, work, (m0, m1) => GemmNT(a.F, b.F, cc == null ? default : cc.F, cm, cn, o.F, m0, m1, 0, N, K, N));
        else ForRange(N, 32, work, (n0, n1) => GemmNT(a.F, b.F, cc == null ? default : cc.F, cm, cn, o.F, 0, M, n0, n1, K, N));
        return [o];
    }

    private static Tensor[] LayerNorm(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, scale = x[1]!;
        Tensor? bias = x.Length > 2 ? x[2] : null;
        if (a.Type != DType.Float || scale.Type != DType.Float) throw new BotNetRefusedException("graph: LayerNormalization is implemented for float");
        int D = a.Shape[^1];
        if (scale.Count != D || (bias != null && bias.Count != D)) throw new InvalidDataException("LayerNormalization: scale / bias size");
        float eps = n.Float("epsilon", 1e-5f);
        Tensor o = Tensor.Alloc(DType.Float, a.Shape);
        ReadOnlySpan<float> s = a.F, sc = scale.F, bi = bias == null ? default : bias.F;
        Span<float> d = o.F;
        int rows = D == 0 ? 0 : a.Count / D;
        for (int r = 0; r < rows; r++)
        {
            ReadOnlySpan<float> row = s.Slice(r * D, D);
            float mean = 0, meanSq = 0;
            for (int i = 0; i < D; i++) { float v = row[i]; mean += v; meanSq += v * v; }   // ORT CPU: sum and sum of squares, float, in order
            mean /= D;
            float inv = MathF.Sqrt(meanSq / D - mean * mean + eps);
            Span<float> y = d.Slice(r * D, D);
            if (bias == null) for (int i = 0; i < D; i++) y[i] = (row[i] - mean) / inv * sc[i];
            else for (int i = 0; i < D; i++) y[i] = (row[i] - mean) / inv * sc[i] + bi[i];
        }
        return [o];
    }

    private static Tensor[] Softmax(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        if (a.Type != DType.Float) throw new BotNetRefusedException("graph: Softmax is implemented for float");
        int ax = Shapes.Axis(n.Int("axis", -1), a.Rank);
        if (ax != a.Rank - 1) throw new BotNetRefusedException("graph: Softmax is implemented for the last axis");
        int D = a.Shape[^1];
        Tensor o = Tensor.Alloc(DType.Float, a.Shape);
        ReadOnlySpan<float> s = a.F;
        Span<float> d = o.F;
        int rows = D == 0 ? 0 : a.Count / D;
        for (int r = 0; r < rows; r++)
        {
            ReadOnlySpan<float> row = s.Slice(r * D, D);
            Span<float> y = d.Slice(r * D, D);
            float mx = row[0];
            for (int i = 1; i < D; i++) mx = Math.Max(mx, row[i]);
            float sum = 0;
            for (int i = 0; i < D; i++) { float e = MathF.Exp(row[i] - mx); y[i] = e; sum += e; }
            float inv = 1.0f / sum;
            for (int i = 0; i < D; i++) y[i] *= inv;
        }
        return [o];
    }
}
