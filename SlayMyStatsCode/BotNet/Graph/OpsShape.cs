using System.Numerics;

namespace SlayMyStats.SlayMyStatsCode.BotNet.Graph;

/// <summary>Shape and data-movement ops: Reshape, Squeeze, Unsqueeze, Shape, Slice, Concat, Split, Expand, Transpose, Range, ConstantOfShape.</summary>
public static partial class Ops
{
    /// <summary>Copies <paramref name="src"/> into a tensor of <paramref name="os"/>, reading element (i0,i1,..) at baseOff + sum(i_d * st[d]) (strides in elements; 0 repeats).</summary>
    private static Tensor Strided(Tensor src, int baseOff, int[] st, int[] os) => DTypes.Size(src.Type) switch
    {
        8 => StridedT<long>(src, baseOff, st, os),
        4 => StridedT<int>(src, baseOff, st, os),
        2 => StridedT<short>(src, baseOff, st, os),
        _ => StridedT<byte>(src, baseOff, st, os)
    };

    private static Tensor StridedT<T>(Tensor src, int baseOff, int[] st, int[] os) where T : unmanaged
    {
        Tensor o = Tensor.Alloc(src.Type, os);
        Span<T> d = o.As<T>();
        ReadOnlySpan<T> s = src.As<T>();
        if (d.Length == 0) return o;
        int r = os.Length;
        if (r == 0) { d[0] = s[baseOff]; return o; }
        int inner = os[r - 1], si = st[r - 1];
        var idx = new int[r];
        int off = baseOff;
        for (int p = 0; p < d.Length; p += inner)
        {
            if (si == 1) s.Slice(off, inner).CopyTo(d.Slice(p, inner));
            else if (si == 0) d.Slice(p, inner).Fill(s[off]);
            else for (int j = 0, q = off; j < inner; j++, q += si) d[p + j] = s[q];
            for (int k = r - 2; k >= 0; k--)
            {
                idx[k]++; off += st[k];
                if (idx[k] < os[k]) break;
                off -= st[k] * os[k]; idx[k] = 0;
            }
        }
        return o;
    }

    private static Tensor[] Reshape(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        long[] want = x[1]!.ToLongs();
        bool allowZero = n.Int("allowzero", 0) == 1;
        var os = new int[want.Length];
        int infer = -1;
        long known = 1;
        for (int i = 0; i < want.Length; i++)
        {
            long v = want[i];
            if (v == 0 && !allowZero)
            {
                if (i >= a.Rank) throw new InvalidDataException("Reshape: 0 beyond the input rank");
                v = a.Shape[i];
            }
            if (v == -1)
            {
                if (infer >= 0) throw new InvalidDataException("Reshape: two -1");
                infer = i;
            }
            else
            {
                if (v < 0) throw new InvalidDataException("Reshape: negative dimension");
                os[i] = (int)v;
                known *= v;
            }
        }
        if (infer >= 0)
        {
            if (known == 0 || a.Count % known != 0) throw new InvalidDataException($"Reshape: {a} to [{string.Join(",", want)}]");
            os[infer] = (int)(a.Count / known);
        }
        if (Shapes.Count(os) != a.Count) throw new InvalidDataException($"Reshape: {a} to [{string.Join(",", want)}]");
        return [a.Reshaped(os)];
    }

    private static Tensor[] Unsqueeze(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        long[] axes = x[1]!.ToLongs();
        int r = a.Rank + axes.Length;
        var isNew = new bool[r];
        foreach (long ax in axes)
        {
            int k = Shapes.Axis(ax, r);
            if (isNew[k]) throw new InvalidDataException("Unsqueeze: repeated axis");
            isNew[k] = true;
        }
        var os = new int[r];
        for (int i = 0, j = 0; i < r; i++) os[i] = isNew[i] ? 1 : a.Shape[j++];
        return [a.Reshaped(os)];
    }

    private static Tensor[] Squeeze(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        var drop = new bool[a.Rank];
        if (x.Length > 1 && x[1] != null)
        {
            foreach (long ax in x[1]!.ToLongs())
            {
                int k = Shapes.Axis(ax, a.Rank);
                if (a.Shape[k] != 1) throw new InvalidDataException($"Squeeze: axis {ax} has size {a.Shape[k]}");
                drop[k] = true;
            }
        }
        else for (int i = 0; i < drop.Length; i++) drop[i] = a.Shape[i] == 1;
        return [a.Reshaped(a.Shape.Where((_, i) => !drop[i]).ToArray())];
    }

    private static Tensor[] ShapeOp(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        long start = n.Int("start", 0), end = n.Int("end", a.Rank);
        if (start < 0) start += a.Rank;
        if (end < 0) end += a.Rank;
        start = Math.Clamp(start, 0, a.Rank);
        end = Math.Clamp(end, 0, a.Rank);
        int len = (int)Math.Max(0, end - start);
        Tensor o = Tensor.Alloc(DType.Int64, [len]);
        for (int i = 0; i < len; i++) o.L[i] = a.Shape[start + i];
        return [o];
    }

    private static Tensor[] Slice(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        long[] starts = x[1]!.ToLongs(), ends = x[2]!.ToLongs();
        long[]? axes = x.Length > 3 && x[3] != null ? x[3]!.ToLongs() : null;
        long[]? steps = x.Length > 4 && x[4] != null ? x[4]!.ToLongs() : null;
        if (starts.Length != ends.Length) throw new InvalidDataException("Slice: starts and ends differ in length");
        int r = a.Rank;
        var begin = new long[r];
        var step = new long[r];
        var os = (int[])a.Shape.Clone();
        Array.Fill(step, 1);
        for (int i = 0; i < starts.Length; i++)
        {
            int ax = Shapes.Axis(axes != null ? axes[i] : i, r);
            long d = a.Shape[ax], s = steps != null ? steps[i] : 1;
            if (s == 0) throw new InvalidDataException("Slice: step 0");
            long b = starts[i], e = ends[i];
            if (b < 0) b += d;
            if (e < 0) e += d;
            if (s > 0) { b = Math.Clamp(b, 0, d); e = Math.Clamp(e, 0, d); }
            else { b = Math.Clamp(b, 0, d - 1); e = Math.Clamp(e, -1, d - 1); }
            long len = s > 0 ? (e - b + s - 1) / s : (b - e + (-s) - 1) / (-s);
            os[ax] = (int)Math.Max(0, len);
            begin[ax] = b;
            step[ax] = s;
        }
        int[] st = Shapes.Strides(a.Shape);
        int off = 0;
        var ss = new int[r];
        for (int i = 0; i < r; i++)
        {
            ss[i] = (int)(st[i] * step[i]);
            if (os[i] > 0) off += (int)(begin[i] * st[i]);
        }
        return [Strided(a, off, ss, os)];
    }

    private static Tensor[] Expand(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        long[] want = x[1]!.ToLongs();
        int[] os = Shapes.Broadcast(a.Shape, want.Select(v => (int)v).ToArray());
        if (Shapes.Same(os, a.Shape)) return [a];
        return [Strided(a, 0, Shapes.BroadcastStrides(a.Shape, os), os)];
    }

    private static Tensor[] Transpose(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        long[]? perm = n.Ints("perm");
        int r = a.Rank;
        int[] p = perm == null ? Enumerable.Range(0, r).Reverse().ToArray() : perm.Select(v => (int)v).ToArray();
        if (p.Length != r || p.Distinct().Count() != r) throw new InvalidDataException($"Transpose: perm for rank {r}");
        int[] st = Shapes.Strides(a.Shape);
        var os = new int[r];
        var ss = new int[r];
        for (int i = 0; i < r; i++) { os[i] = a.Shape[p[i]]; ss[i] = st[p[i]]; }
        return [Strided(a, 0, ss, os)];
    }

    private static Tensor[] Concat(GNode n, Tensor?[] x)
    {
        Tensor f = x[0]!;
        int ax = Shapes.Axis(n.Int("axis", 0), f.Rank);
        int total = 0;
        foreach (Tensor? t in x)
        {
            if (t!.Type != f.Type || t.Rank != f.Rank) throw new InvalidDataException($"Concat: {f} with {t}");
            for (int i = 0; i < f.Rank; i++) if (i != ax && t.Shape[i] != f.Shape[i]) throw new InvalidDataException($"Concat: {f} with {t}");
            total += t.Shape[ax];
        }
        var os = (int[])f.Shape.Clone();
        os[ax] = total;
        Tensor o = Tensor.Alloc(f.Type, os);
        int es = DTypes.Size(f.Type);
        long outer = 1, inner = 1;
        for (int i = 0; i < ax; i++) outer *= os[i];
        for (int i = ax + 1; i < os.Length; i++) inner *= os[i];
        long rowBytes = total * inner * es;
        long at = 0;
        foreach (Tensor? t in x)
        {
            long chunk = t!.Shape[ax] * inner * es;
            for (long ou = 0; ou < outer; ou++)
                Buffer.BlockCopy(t.Data, (int)(ou * chunk), o.Data, (int)(ou * rowBytes + at), (int)chunk);
            at += chunk;
        }
        return [o];
    }

    private static Tensor[] Split(GNode n, Tensor?[] x)
    {
        Tensor a = x[0]!;
        int ax = Shapes.Axis(n.Int("axis", 0), a.Rank);
        int outs = n.Out.Length;
        int dim = a.Shape[ax];
        var sizes = new int[outs];
        if (x.Length > 1 && x[1] != null)
        {
            long[] sp = x[1]!.ToLongs();
            if (sp.Length != outs || sp.Sum() != dim) throw new InvalidDataException("Split: sizes do not add up");
            for (int i = 0; i < outs; i++) sizes[i] = (int)sp[i];
        }
        else
        {
            if (n.Int("num_outputs", outs) != outs) throw new InvalidDataException("Split: num_outputs differs from the outputs");
            int chunk = (dim + outs - 1) / outs;
            for (int i = 0; i < outs; i++) sizes[i] = Math.Max(0, Math.Min(chunk, dim - i * chunk));
        }
        int es = DTypes.Size(a.Type);
        long outer = 1, inner = 1;
        for (int i = 0; i < ax; i++) outer *= a.Shape[i];
        for (int i = ax + 1; i < a.Rank; i++) inner *= a.Shape[i];
        var res = new Tensor[outs];
        long at = 0;
        for (int k = 0; k < outs; k++)
        {
            var os = (int[])a.Shape.Clone();
            os[ax] = sizes[k];
            Tensor o = Tensor.Alloc(a.Type, os);
            long chunk = sizes[k] * inner * es, rowBytes = dim * inner * es;
            for (long ou = 0; ou < outer; ou++)
                Buffer.BlockCopy(a.Data, (int)(ou * rowBytes + at), o.Data, (int)(ou * chunk), (int)chunk);
            at += chunk;
            res[k] = o;
        }
        return res;
    }

    private static Tensor[] Range(GNode n, Tensor?[] x)
    {
        if (x[0]!.Type != DType.Int64 || x[1]!.Type != DType.Int64 || x[2]!.Type != DType.Int64 || x[0]!.Count != 1 || x[1]!.Count != 1 || x[2]!.Count != 1)
            throw new BotNetRefusedException("graph: Range is implemented for int64 scalars only");
        long s = x[0]!.L[0], l = x[1]!.L[0], d = x[2]!.L[0];
        if (d == 0) throw new InvalidDataException("Range: delta 0");
        long cnt = d > 0 ? (l - s + d - 1) / d : (s - l + (-d) - 1) / (-d);
        cnt = Math.Max(0, cnt);
        Tensor o = Tensor.Alloc(DType.Int64, [(int)cnt]);
        for (int i = 0; i < cnt; i++) o.L[i] = s + i * d;
        return [o];
    }

    private static Tensor[] ConstantOfShape(GNode n, Tensor?[] x)
    {
        long[] dims = x[0]!.ToLongs();
        var os = dims.Select(v => (int)v).ToArray();
        Tensor? v = n.TensorAttr("value");
        DType t = v?.Type ?? DType.Float;
        Tensor o = Tensor.Alloc(t, os);
        if (v != null)
        {
            int es = DTypes.Size(t);
            if (v.Count != 1) throw new InvalidDataException("ConstantOfShape: value must hold one element");
            if (v.Data.Any(b => b != 0))
                for (int i = 0; i < o.Count; i++) Buffer.BlockCopy(v.Data, 0, o.Data, i * es, es);
        }
        return [o];
    }
}
