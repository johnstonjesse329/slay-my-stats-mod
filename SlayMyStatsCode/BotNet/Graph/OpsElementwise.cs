using System.Numerics;
using System.Runtime.InteropServices;

namespace SlayMyStats.SlayMyStatsCode.BotNet.Graph;

/// <summary>Elementwise ops with numpy broadcasting: arithmetic, comparisons, logic, the unary float functions, Cast, Where, Clip.</summary>
public static partial class Ops
{
    private interface IBin<TA, TO> where TA : unmanaged where TO : unmanaged
    {
        static abstract TO Do(TA a, TA b);
    }

    private struct AddOp<T> : IBin<T, T> where T : unmanaged, INumber<T> { public static T Do(T a, T b) => a + b; }
    private struct SubOp<T> : IBin<T, T> where T : unmanaged, INumber<T> { public static T Do(T a, T b) => a - b; }
    private struct MulOp<T> : IBin<T, T> where T : unmanaged, INumber<T> { public static T Do(T a, T b) => a * b; }
    private struct DivOp<T> : IBin<T, T> where T : unmanaged, INumber<T> { public static T Do(T a, T b) => a / b; }   // integers truncate toward zero, like ONNX / C++
    private struct MinOp<T> : IBin<T, T> where T : unmanaged, INumber<T> { public static T Do(T a, T b) => T.Min(a, b); }
    private struct MaxOp<T> : IBin<T, T> where T : unmanaged, INumber<T> { public static T Do(T a, T b) => T.Max(a, b); }
    private struct ModOp<T> : IBin<T, T> where T : unmanaged, IBinaryInteger<T>   // fmod=0: the result takes the sign of the divisor
    {
        public static T Do(T a, T b)
        {
            if (b == T.Zero) throw new DivideByZeroException("Mod by zero");
            T r = a % b;
            return r != T.Zero && (r < T.Zero) != (b < T.Zero) ? r + b : r;
        }
    }
    private struct AndBitsOp<T> : IBin<T, T> where T : unmanaged, IBinaryInteger<T> { public static T Do(T a, T b) => a & b; }
    private struct GtOp<T> : IBin<T, bool> where T : unmanaged, INumber<T> { public static bool Do(T a, T b) => a > b; }
    private struct GeOp<T> : IBin<T, bool> where T : unmanaged, INumber<T> { public static bool Do(T a, T b) => a >= b; }
    private struct LtOp<T> : IBin<T, bool> where T : unmanaged, INumber<T> { public static bool Do(T a, T b) => a < b; }
    private struct LeOp<T> : IBin<T, bool> where T : unmanaged, INumber<T> { public static bool Do(T a, T b) => a <= b; }
    private struct EqOp<T> : IBin<T, bool> where T : unmanaged, INumber<T> { public static bool Do(T a, T b) => a == b; }
    private struct EqByteOp : IBin<byte, bool> { public static bool Do(byte a, byte b) => a == b; }
    private struct LogicAnd : IBin<byte, bool> { public static bool Do(byte a, byte b) => a != 0 && b != 0; }
    private struct LogicOr : IBin<byte, bool> { public static bool Do(byte a, byte b) => a != 0 || b != 0; }
    private struct PowF : IBin<float, float>
    {
        public static float Do(float a, float b) => (float)Math.Pow(a, b);
    }
    private struct PowI : IBin<int, int>
    {
        public static int Do(int a, int b) => (int)Math.Pow(a, b);
    }

    private static Tensor Binary<TA, TO, TOp>(Tensor a, Tensor b, DType outType)
        where TA : unmanaged where TO : unmanaged where TOp : IBin<TA, TO>
    {
        ReadOnlySpan<TA> sa = a.As<TA>(), sb = b.As<TA>();
        bool same = Shapes.Same(a.Shape, b.Shape);
        int[] os = same ? a.Shape : Shapes.Broadcast(a.Shape, b.Shape);
        Tensor o = Tensor.Alloc(outType, os);
        Span<TO> so = o.As<TO>();
        if (same)
        {
            for (int i = 0; i < so.Length; i++) so[i] = TOp.Do(sa[i], sb[i]);
        }
        else if (b.Count == 1 && Shapes.Same(os, a.Shape))
        {
            TA y = sb[0];
            for (int i = 0; i < so.Length; i++) so[i] = TOp.Do(sa[i], y);
        }
        else if (a.Count == 1 && Shapes.Same(os, b.Shape))
        {
            TA x = sa[0];
            for (int i = 0; i < so.Length; i++) so[i] = TOp.Do(x, sb[i]);
        }
        else if (so.Length > 0)
        {
            int[] ta = Shapes.BroadcastStrides(a.Shape, os), tb = Shapes.BroadcastStrides(b.Shape, os);
            int r = os.Length, inner = os[r - 1], ia = ta[r - 1], ib = tb[r - 1];
            var idx = new int[r];
            int offA = 0, offB = 0;
            for (int p = 0; p < so.Length; p += inner)
            {
                int xa = offA, xb = offB;
                for (int j = 0; j < inner; j++, xa += ia, xb += ib) so[p + j] = TOp.Do(sa[xa], sb[xb]);
                for (int d = r - 2; d >= 0; d--)
                {
                    idx[d]++; offA += ta[d]; offB += tb[d];
                    if (idx[d] < os[d]) break;
                    offA -= ta[d] * os[d]; offB -= tb[d] * os[d]; idx[d] = 0;
                }
            }
        }
        return o;
    }

    private interface IVecOp
    {
        static abstract Vector<float> V(Vector<float> a, Vector<float> b);
        static abstract float S(float a, float b);
    }
    private struct VAdd : IVecOp { public static Vector<float> V(Vector<float> a, Vector<float> b) => a + b; public static float S(float a, float b) => a + b; }
    private struct VSub : IVecOp { public static Vector<float> V(Vector<float> a, Vector<float> b) => a - b; public static float S(float a, float b) => a - b; }
    private struct VMul : IVecOp { public static Vector<float> V(Vector<float> a, Vector<float> b) => a * b; public static float S(float a, float b) => a * b; }
    private struct VDiv : IVecOp { public static Vector<float> V(Vector<float> a, Vector<float> b) => a / b; public static float S(float a, float b) => a / b; }

    /// <summary>Float Add / Sub / Mul / Div over Vector&lt;float&gt; (the same IEEE results as the scalar loop) for the common layouts: equal shapes, a scalar on either
    /// side, or one operand that is a repeating trailing block of the other (a bias row). Null when the layout is another one.</summary>
    private static Tensor? FloatFast<TOp>(Tensor a, Tensor b) where TOp : IVecOp
    {
        Tensor big, small;
        bool bSmall;
        if (Shapes.Same(a.Shape, b.Shape)) { big = a; small = b; bSmall = true; }
        else if (b.Count == 1 && b.Rank <= a.Rank) { big = a; small = b; bSmall = true; }
        else if (a.Count == 1 && a.Rank <= b.Rank) { big = b; small = a; bSmall = false; }
        else if (b.Rank <= a.Rank && IsTrailingBlock(a.Shape, b.Shape)) { big = a; small = b; bSmall = true; }
        else if (a.Rank <= b.Rank && IsTrailingBlock(b.Shape, a.Shape)) { big = b; small = a; bSmall = false; }
        else return null;
        int period = small.Count, n = big.Count;
        Tensor o = Tensor.Alloc(DType.Float, big.Shape);
        ReadOnlySpan<float> sb = big.F, ss = small.F;
        Span<float> d = o.F;
        int W = Vector<float>.Count;
        if (n == 0) return o;
        if (period == 1)
        {
            float x = ss[0];
            var vx = new Vector<float>(x);
            int i = 0;
            for (; i + W <= n; i += W) (bSmall ? TOp.V(new Vector<float>(sb.Slice(i)), vx) : TOp.V(vx, new Vector<float>(sb.Slice(i)))).CopyTo(d.Slice(i));
            for (; i < n; i++) d[i] = bSmall ? TOp.S(sb[i], x) : TOp.S(x, sb[i]);
        }
        else
        {
            for (int r = 0; r < n; r += period)
            {
                ReadOnlySpan<float> row = sb.Slice(r, period);
                Span<float> dr = d.Slice(r, period);
                int i = 0;
                for (; i + W <= period; i += W)
                {
                    var va = new Vector<float>(row.Slice(i));
                    var vb = new Vector<float>(ss.Slice(i));
                    (bSmall ? TOp.V(va, vb) : TOp.V(vb, va)).CopyTo(dr.Slice(i));
                }
                for (; i < period; i++) dr[i] = bSmall ? TOp.S(row[i], ss[i]) : TOp.S(ss[i], row[i]);
            }
        }
        return o;
    }

    /// <summary>True when <paramref name="small"/> (leading 1s dropped) equals the last dimensions of <paramref name="big"/>.</summary>
    private static bool IsTrailingBlock(int[] big, int[] small)
    {
        int s = 0;
        while (s < small.Length && small[s] == 1) s++;
        int len = small.Length - s;
        if (len == 0 || len > big.Length) return false;
        for (int i = 0; i < len; i++) if (small[s + i] != big[big.Length - len + i]) return false;
        return true;
    }

    private static Tensor Num<T>(string op, Tensor a, Tensor b) where T : unmanaged, INumber<T>
    {
        if (typeof(T) == typeof(float))
        {
            Tensor? fast = op switch
            {
                "Add" => FloatFast<VAdd>(a, b),
                "Sub" => FloatFast<VSub>(a, b),
                "Mul" => FloatFast<VMul>(a, b),
                "Div" => FloatFast<VDiv>(a, b),
                _ => null
            };
            if (fast != null) return fast;
        }
        DType t = a.Type;
        return op switch
        {
            "Add" => Binary<T, T, AddOp<T>>(a, b, t),
            "Sub" => Binary<T, T, SubOp<T>>(a, b, t),
            "Mul" => Binary<T, T, MulOp<T>>(a, b, t),
            "Div" => Binary<T, T, DivOp<T>>(a, b, t),
            "Min" => Binary<T, T, MinOp<T>>(a, b, t),
            "Max" => Binary<T, T, MaxOp<T>>(a, b, t),
            _ => throw new BotNetRefusedException($"graph: {op} is not an arithmetic op")
        };
    }

    private static Tensor[] Arith(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, b = x[1]!;
        if (a.Type != b.Type) throw new InvalidDataException($"{n.Op}: {a} with {b}");
        return [a.Type switch
        {
            DType.Float => Num<float>(n.Op, a, b),
            DType.Int64 => Num<long>(n.Op, a, b),
            DType.Int32 => Num<int>(n.Op, a, b),
            _ => throw new BotNetRefusedException($"graph: {n.Op} on {a.Type} is not implemented")
        }];
    }

    private static Tensor Cmp<T>(string op, Tensor a, Tensor b) where T : unmanaged, INumber<T> => op switch
    {
        "Greater" => Binary<T, bool, GtOp<T>>(a, b, DType.Bool),
        "GreaterOrEqual" => Binary<T, bool, GeOp<T>>(a, b, DType.Bool),
        "Less" => Binary<T, bool, LtOp<T>>(a, b, DType.Bool),
        "LessOrEqual" => Binary<T, bool, LeOp<T>>(a, b, DType.Bool),
        "Equal" => Binary<T, bool, EqOp<T>>(a, b, DType.Bool),
        _ => throw new BotNetRefusedException($"graph: {op} is not a comparison")
    };

    private static Tensor[] Compare(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, b = x[1]!;
        if (a.Type != b.Type) throw new InvalidDataException($"{n.Op}: {a} with {b}");
        return [a.Type switch
        {
            DType.Float => Cmp<float>(n.Op, a, b),
            DType.Int64 => Cmp<long>(n.Op, a, b),
            DType.Int32 => Cmp<int>(n.Op, a, b),
            DType.UInt8 when n.Op == "Equal" => Binary<byte, bool, EqByteOp>(a, b, DType.Bool),
            DType.Bool when n.Op == "Equal" => Binary<byte, bool, EqByteOp>(a, b, DType.Bool),
            _ => throw new BotNetRefusedException($"graph: {n.Op} on {a.Type} is not implemented")
        }];
    }

    private static Tensor[] AndOr(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, b = x[1]!;
        if (a.Type != DType.Bool || b.Type != DType.Bool) throw new InvalidDataException($"{n.Op}: {a} with {b}");
        return [n.Op == "And" ? Binary<byte, bool, LogicAnd>(a, b, DType.Bool) : Binary<byte, bool, LogicOr>(a, b, DType.Bool)];
    }

    private static Tensor[] BitwiseAnd(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, b = x[1]!;
        return [a.Type switch
        {
            DType.Int64 when b.Type == DType.Int64 => Binary<long, long, AndBitsOp<long>>(a, b, DType.Int64),
            DType.Int32 when b.Type == DType.Int32 => Binary<int, int, AndBitsOp<int>>(a, b, DType.Int32),
            _ => throw new BotNetRefusedException($"graph: BitwiseAnd on {a} and {b} is not implemented")
        }];
    }

    private static Tensor[] Mod(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, b = x[1]!;
        return [a.Type switch
        {
            DType.Int64 when b.Type == DType.Int64 => Binary<long, long, ModOp<long>>(a, b, DType.Int64),
            DType.Int32 when b.Type == DType.Int32 => Binary<int, int, ModOp<int>>(a, b, DType.Int32),
            _ => throw new BotNetRefusedException($"graph: Mod on {a} and {b} is not implemented")
        }];
    }

    private static Tensor[] Pow(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!, b = x[1]!;
        if (a.Type == DType.Float && b.Type == DType.Float)
        {
            if (b.Count == 1)
            {
                float e = b.F[0];
                if (e == 2f) return [Binary<float, float, MulOp<float>>(a, a, DType.Float)];   // x*x, as ORT does for a scalar exponent 2
                if (e == 3f)
                {
                    Tensor sq = Binary<float, float, MulOp<float>>(a, a, DType.Float);
                    return [Binary<float, float, MulOp<float>>(sq, a, DType.Float)];
                }
            }
            return [Binary<float, float, PowF>(a, b, DType.Float)];
        }
        if (a.Type == DType.Int32 && b.Type == DType.Int32) return [Binary<int, int, PowI>(a, b, DType.Int32)];
        throw new BotNetRefusedException($"graph: Pow on {a} and {b} is not implemented");
    }

    private static Tensor[] Not(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        Tensor o = Tensor.Alloc(DType.Bool, a.Shape);
        Span<byte> s = a.U, d = o.U;
        for (int i = 0; i < d.Length; i++) d[i] = s[i] == 0 ? (byte)1 : (byte)0;
        return [o];
    }

    private static Tensor[] IsNaN(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        Tensor o = Tensor.Alloc(DType.Bool, a.Shape);
        Span<float> s = a.F;
        Span<bool> d = o.B;
        for (int i = 0; i < d.Length; i++) d[i] = float.IsNaN(s[i]);
        return [o];
    }

    private static Tensor[] UnaryFloat(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        if (a.Type != DType.Float) throw new BotNetRefusedException($"graph: {n.Op} on {a.Type} is not implemented");
        Tensor o = Tensor.Alloc(DType.Float, a.Shape);
        Span<float> s = a.F, d = o.F;
        switch (n.Op)
        {
            case "Abs": for (int i = 0; i < d.Length; i++) d[i] = MathF.Abs(s[i]); break;
            case "Neg": for (int i = 0; i < d.Length; i++) d[i] = -s[i]; break;
            case "Sign": for (int i = 0; i < d.Length; i++) d[i] = s[i] > 0 ? 1f : s[i] < 0 ? -1f : s[i] == 0 ? 0f : s[i]; break;
            case "Floor": for (int i = 0; i < d.Length; i++) d[i] = MathF.Floor(s[i]); break;
            case "Round": for (int i = 0; i < d.Length; i++) d[i] = MathF.Round(s[i], MidpointRounding.ToEven); break;
            case "Log": for (int i = 0; i < d.Length; i++) d[i] = MathF.Log(s[i]); break;
            case "Tanh": TanhF(s, d); break;
            default: throw new BotNetRefusedException($"graph: {n.Op} is not a float unary op");
        }
        return [o];
    }

    // tanh as a rational polynomial in x (odd numerator / even denominator) over [-9, 9]: relative error ~1e-7, the form ORT's CPU provider uses
    private const float TA1 = 4.89352455891786e-03f, TA3 = 6.37261928875436e-04f, TA5 = 1.48572235717979e-05f, TA7 = 5.12229709037114e-08f,
        TA9 = -8.60467152213735e-11f, TA11 = 2.00018790482477e-13f, TA13 = -2.76076847742355e-16f,
        TB0 = 4.89352518554385e-03f, TB2 = 2.26843463243900e-03f, TB4 = 1.18534705686654e-04f, TB6 = 1.19825839466702e-06f;

    private static void TanhF(ReadOnlySpan<float> s, Span<float> d)
    {
        int W = Vector<float>.Count, i = 0;
        var lo = new Vector<float>(-9f); var hi = new Vector<float>(9f);
        for (; i + W <= s.Length; i += W)
        {
            Vector<float> x = Vector.Min(Vector.Max(new Vector<float>(s.Slice(i)), lo), hi);
            Vector<float> x2 = x * x;
            Vector<float> p = Mad(x2, new Vector<float>(TA13), new Vector<float>(TA11));
            p = Mad(x2, p, new Vector<float>(TA9)); p = Mad(x2, p, new Vector<float>(TA7)); p = Mad(x2, p, new Vector<float>(TA5));
            p = Mad(x2, p, new Vector<float>(TA3)); p = Mad(x2, p, new Vector<float>(TA1)); p *= x;
            Vector<float> q = Mad(x2, new Vector<float>(TB6), new Vector<float>(TB4));
            q = Mad(x2, q, new Vector<float>(TB2)); q = Mad(x2, q, new Vector<float>(TB0));
            (p / q).CopyTo(d.Slice(i));
        }
        for (; i < s.Length; i++)
        {
            float v = s[i];
            if (float.IsNaN(v)) { d[i] = v; continue; }
            float x = Math.Clamp(v, -9f, 9f), x2 = x * x;
            float p = Fm(x2, TA13, TA11);
            p = Fm(x2, p, TA9); p = Fm(x2, p, TA7); p = Fm(x2, p, TA5); p = Fm(x2, p, TA3); p = Fm(x2, p, TA1); p *= x;
            float q = Fm(x2, TB6, TB4);
            q = Fm(x2, q, TB2); q = Fm(x2, q, TB0);
            d[i] = p / q;
        }
    }

    private static float Fm(float a, float b, float c) => UseFma ? MathF.FusedMultiplyAdd(a, b, c) : a * b + c;

    private static Tensor ClipT<T>(Tensor a, Tensor? lo, Tensor? hi) where T : unmanaged, INumber<T>
    {
        Tensor o = Tensor.Alloc(a.Type, a.Shape);
        ReadOnlySpan<T> s = a.As<T>();
        Span<T> d = o.As<T>();
        bool hasLo = lo != null, hasHi = hi != null;
        T l = hasLo ? lo!.As<T>()[0] : default, h = hasHi ? hi!.As<T>()[0] : default;
        for (int i = 0; i < d.Length; i++)
        {
            T v = s[i];
            if (hasLo && v < l) v = l;          // min(max(x, lo), hi), as ORT does: NaN passes through
            if (hasHi && h < v) v = h;
            d[i] = v;
        }
        return o;
    }

    private static Tensor[] Clip(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        Tensor? lo = x.Length > 1 ? x[1] : null, hi = x.Length > 2 ? x[2] : null;
        if ((lo != null && (lo.Count != 1 || lo.Type != a.Type)) || (hi != null && (hi.Count != 1 || hi.Type != a.Type)))
            throw new InvalidDataException("Clip: min and max must be scalars of the data type");
        return [a.Type switch
        {
            DType.Float => ClipT<float>(a, lo, hi),
            DType.Int64 => ClipT<long>(a, lo, hi),
            DType.Int32 => ClipT<int>(a, lo, hi),
            _ => throw new BotNetRefusedException($"graph: Clip on {a.Type} is not implemented")
        }];
    }

    private static int F2I(float v) => float.IsNaN(v) || v >= 2147483648f || v < -2147483648f ? int.MinValue : (int)v;   // x86 cvttss2si, as ORT's C++ cast
    private static long F2L(float v) => float.IsNaN(v) || v >= 9223372036854775808f || v < -9223372036854775808f ? long.MinValue : (long)v;

    private static Tensor[] Cast(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        DType to = DTypes.FromOnnx(n.Int("to", 0));
        Tensor o = Tensor.Alloc(to, a.Shape);
        switch (a.Type, to)
        {
            case (DType.Bool, DType.Float): { var s = a.U; var d = o.F; for (int i = 0; i < d.Length; i++) d[i] = s[i] != 0 ? 1f : 0f; break; }
            case (DType.Int32, DType.Float): { var s = a.I; var d = o.F; for (int i = 0; i < d.Length; i++) d[i] = s[i]; break; }
            case (DType.Int64, DType.Float): { var s = a.L; var d = o.F; for (int i = 0; i < d.Length; i++) d[i] = s[i]; break; }
            case (DType.Int32, DType.Int64): { var s = a.I; var d = o.L; for (int i = 0; i < d.Length; i++) d[i] = s[i]; break; }
            case (DType.Bool, DType.Int64): { var s = a.U; var d = o.L; for (int i = 0; i < d.Length; i++) d[i] = s[i] != 0 ? 1 : 0; break; }
            case (DType.Float, DType.Int32): { var s = a.F; var d = o.I; for (int i = 0; i < d.Length; i++) d[i] = F2I(s[i]); break; }
            case (DType.Float, DType.Int64): { var s = a.F; var d = o.L; for (int i = 0; i < d.Length; i++) d[i] = F2L(s[i]); break; }
            case (DType.Int64, DType.Int32): { var s = a.L; var d = o.I; for (int i = 0; i < d.Length; i++) d[i] = unchecked((int)s[i]); break; }
            case (DType.Int64, DType.Bool): { var s = a.L; var d = o.U; for (int i = 0; i < d.Length; i++) d[i] = s[i] != 0 ? (byte)1 : (byte)0; break; }
            case (DType.Int16, DType.Int32): { var s = a.S; var d = o.I; for (int i = 0; i < d.Length; i++) d[i] = s[i]; break; }
            case (DType.Int32, DType.Int16): { var s = a.I; var d = o.S; for (int i = 0; i < d.Length; i++) d[i] = unchecked((short)s[i]); break; }
            case (DType.Int64, DType.UInt8): { var s = a.L; var d = o.U; for (int i = 0; i < d.Length; i++) d[i] = unchecked((byte)s[i]); break; }
            default:
            {
                if (a.Type == DType.Float) throw new BotNetRefusedException($"graph: Cast {a.Type} -> {to} is not implemented");
                for (int i = 0; i < a.Count; i++)
                {
                    long v = a.Type switch { DType.Int64 or DType.UInt64 => a.L[i], DType.Int32 => a.I[i], DType.UInt32 => (uint)a.I[i], DType.Int16 => a.S[i], DType.Bool => a.U[i] != 0 ? 1 : 0, _ => a.U[i] };
                    switch (to)
                    {
                        case DType.Int64: case DType.UInt64: o.L[i] = v; break;
                        case DType.Int32: case DType.UInt32: o.I[i] = unchecked((int)v); break;
                        case DType.Int16: o.S[i] = unchecked((short)v); break;
                        case DType.Bool: o.U[i] = v != 0 ? (byte)1 : (byte)0; break;
                        case DType.Float: o.F[i] = v; break;
                        default: o.U[i] = unchecked((byte)v); break;
                    }
                }
                break;
            }
        }
        return [o];
    }

    private static Tensor WhereT<T>(Tensor c, Tensor a, Tensor b) where T : unmanaged
    {
        int[] os = Shapes.Broadcast(Shapes.Broadcast(c.Shape, a.Shape), b.Shape);
        Tensor o = Tensor.Alloc(a.Type, os);
        Span<T> d = o.As<T>();
        ReadOnlySpan<byte> sc = c.U;
        ReadOnlySpan<T> sa = a.As<T>(), sb = b.As<T>();
        if (Shapes.Same(c.Shape, os) && Shapes.Same(a.Shape, os) && Shapes.Same(b.Shape, os))
        {
            for (int i = 0; i < d.Length; i++) d[i] = sc[i] != 0 ? sa[i] : sb[i];
        }
        else if (d.Length > 0)
        {
            int[] tc = Shapes.BroadcastStrides(c.Shape, os), ta = Shapes.BroadcastStrides(a.Shape, os), tb = Shapes.BroadcastStrides(b.Shape, os);
            int r = os.Length;
            var idx = new int[r];
            int oc = 0, oa = 0, ob = 0;
            for (int p = 0; p < d.Length; p++)
            {
                d[p] = sc[oc] != 0 ? sa[oa] : sb[ob];
                for (int k = r - 1; k >= 0; k--)
                {
                    idx[k]++; oc += tc[k]; oa += ta[k]; ob += tb[k];
                    if (idx[k] < os[k]) break;
                    oc -= tc[k] * os[k]; oa -= ta[k] * os[k]; ob -= tb[k] * os[k]; idx[k] = 0;
                }
            }
        }
        return o;
    }

    private static Tensor[] Where(GNode n, Tensor?[] x)
    {
        Tensor c = x[0]!, a = x[1]!, b = x[2]!;
        if (c.Type != DType.Bool || a.Type != b.Type) throw new InvalidDataException($"Where: {c}, {a}, {b}");
        return [DTypes.Size(a.Type) switch
        {
            8 => WhereT<long>(c, a, b),
            4 => WhereT<int>(c, a, b),
            2 => WhereT<short>(c, a, b),
            _ => WhereT<byte>(c, a, b)
        }];
    }
}
