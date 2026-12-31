using System.Runtime.InteropServices;

namespace SlayMyStats.SlayMyStatsCode.BotNet.Graph;

/// <summary>The element types the six networks use. Bool is one byte, 0 or 1.</summary>
public enum DType { Float, Int64, Int32, Int16, UInt8, Bool, UInt32, UInt64 }

public static class DTypes
{
    public static int Size(DType t) => t switch
    {
        DType.Float or DType.Int32 or DType.UInt32 => 4,
        DType.Int64 or DType.UInt64 => 8,
        DType.Int16 => 2,
        _ => 1
    };

    /// <summary>The ONNX TensorProto name as graph.json writes it.</summary>
    public static string Name(DType t) => t switch
    {
        DType.Float => "FLOAT", DType.Int64 => "INT64", DType.Int32 => "INT32",
        DType.Int16 => "INT16", DType.UInt32 => "UINT32", DType.UInt64 => "UINT64", DType.UInt8 => "UINT8", _ => "BOOL"
    };

    /// <summary>The TensorProto enum value a Cast's <c>to</c> attribute carries.</summary>
    public static DType FromOnnx(long code) => code switch
    {
        1 => DType.Float, 2 => DType.UInt8, 5 => DType.Int16, 6 => DType.Int32, 7 => DType.Int64, 9 => DType.Bool, 12 => DType.UInt32, 13 => DType.UInt64,
        _ => throw new BotNetRefusedException($"graph: element type code {code} is not implemented")
    };

    public static DType Parse(string name) => name switch
    {
        "FLOAT" => DType.Float, "INT64" => DType.Int64, "INT32" => DType.Int32,
        "INT16" => DType.Int16, "UINT32" => DType.UInt32, "UINT64" => DType.UInt64, "UINT8" => DType.UInt8, "BOOL" => DType.Bool,
        _ => throw new BotNetRefusedException($"graph: element type {name} is not implemented")
    };
}

/// <summary>Recycles the byte buffers of intermediate tensors: the executor hands a buffer back when the last slot holding it is freed, and
/// <see cref="Tensor.Alloc"/> reuses a cleared buffer of the same length. Keeps the garbage of one run (thousands of small arrays) from piling up.</summary>
public static class BufferPool
{
    private const long MaxPooledBytes = 48L << 20;
    private static readonly Dictionary<int, Stack<byte[]>> Free = new();
    private static long pooled;

    /// <summary>The buffer length used for <paramref name="length"/> bytes: rounded up (to 64, or to a quarter of the leading power of two) so that
    /// screens of different sizes reuse each other's buffers. Tensors read only the first Count elements.</summary>
    public static int Class(int length)
    {
        if (length <= 0) return 0;
        if (length <= 4096) return (length + 63) & ~63;
        long step = System.Numerics.BitOperations.RoundUpToPowerOf2((uint)length) / 8;
        if (step < 1024) step = 1024;
        long c = (length + step - 1) / step * step;
        return c > int.MaxValue ? length : (int)c;
    }

    public static byte[] Rent(int want)
    {
        int length = Class(want);
        lock (Free)
        {
            if (Free.TryGetValue(length, out var st) && st.Count > 0)
            {
                pooled -= length;
                byte[] b = st.Pop();
                Array.Clear(b);
                return b;
            }
        }
        return new byte[length];
    }

    public static void Return(byte[] b)
    {
        if (b.Length == 0) return;
        lock (Free)
        {
            if (pooled + b.Length > MaxPooledBytes) return;
            if (!Free.TryGetValue(b.Length, out var st)) Free[b.Length] = st = new Stack<byte[]>();
            st.Push(b);
            pooled += b.Length;
        }
    }

    public static void Clear() { lock (Free) { Free.Clear(); pooled = 0; } }
}

/// <summary>Counts the executor slots that hold a pooled buffer (views from Reshape share it); at zero the buffer goes back to the pool.</summary>
public sealed class BufferLease(byte[] data)
{
    private int refs;
    public void Hold() => refs++;
    public void Drop() { if (--refs == 0) BufferPool.Return(data); }
}

/// <summary>A dense tensor: element type, shape and the elements as little-endian bytes in C order. Tensors are never changed after an op made them, so a
/// reshape can share the bytes of its input.</summary>
public sealed class Tensor
{
    public DType Type { get; }
    public int[] Shape { get; }
    public byte[] Data { get; }
    public int Count { get; }
    /// <summary>Set for tensors an op allocated from the pool (and views of them); null for weights, inputs and constants.</summary>
    public BufferLease? Lease { get; private set; }

    public Tensor(DType type, int[] shape, byte[] data)
    {
        Type = type;
        Shape = shape;
        Count = Shapes.Count(shape);
        if (data.Length < (long)Count * DTypes.Size(type))
            throw new InvalidDataException($"tensor {DTypes.Name(type)}{Shapes.Text(shape)}: {data.Length} bytes");
        Data = data;
        Bytes = Count * DTypes.Size(type);
    }

    /// <summary>The bytes the elements occupy (the buffer may be longer when it came from the pool).</summary>
    public int Bytes { get; }

    public static Tensor Alloc(DType type, int[] shape)
    {
        byte[] data = BufferPool.Rent(checked(Shapes.Count(shape) * DTypes.Size(type)));
        return new Tensor(type, shape, data) { Lease = new BufferLease(data) };
    }

    public int Rank => Shape.Length;
    public Span<float> F => MemoryMarshal.Cast<byte, float>(Data.AsSpan(0, Bytes));
    public Span<long> L => MemoryMarshal.Cast<byte, long>(Data.AsSpan(0, Bytes));
    public Span<int> I => MemoryMarshal.Cast<byte, int>(Data.AsSpan(0, Bytes));
    public Span<short> S => MemoryMarshal.Cast<byte, short>(Data.AsSpan(0, Bytes));
    public Span<byte> U => Data.AsSpan(0, Bytes);
    public Span<bool> B => MemoryMarshal.Cast<byte, bool>(Data.AsSpan(0, Bytes));
    public Span<T> As<T>() where T : unmanaged => MemoryMarshal.Cast<byte, T>(Data.AsSpan(0, Bytes));

    /// <summary>Same bytes, another shape (same element count).</summary>
    public Tensor Reshaped(int[] shape) => new(Type, shape, Data) { Lease = Lease };

    public static Tensor FromLongs(ReadOnlySpan<long> v, params int[] shape)
    {
        var t = Alloc(DType.Int64, shape.Length == 0 && v.Length != 1 ? [v.Length] : shape);
        v.CopyTo(t.L);
        return t;
    }

    public static Tensor ScalarLong(long v) => FromLongs([v], []);

    /// <summary>The elements of an int64 or int32 tensor as longs (shapes, axes, indices).</summary>
    public long[] ToLongs()
    {
        var r = new long[Count];
        switch (Type)
        {
            case DType.Int64: L.CopyTo(r); break;
            case DType.Int32: { var s = I; for (int i = 0; i < r.Length; i++) r[i] = s[i]; break; }
            default: throw new InvalidOperationException($"{DTypes.Name(Type)} tensor used as integers");
        }
        return r;
    }

    public override string ToString() => $"{DTypes.Name(Type)}{Shapes.Text(Shape)}";
}

public static class Shapes
{
    public static int Count(int[] s)
    {
        long n = 1;
        foreach (int d in s) n *= d;
        if (n > int.MaxValue) throw new InvalidDataException("tensor too large");
        return (int)n;
    }

    public static int[] Strides(int[] s)
    {
        var st = new int[s.Length];
        int acc = 1;
        for (int i = s.Length - 1; i >= 0; i--) { st[i] = acc; acc *= s[i]; }
        return st;
    }

    public static string Text(int[] s) => "[" + string.Join(",", s) + "]";

    public static bool Same(int[] a, int[] b) => a.AsSpan().SequenceEqual(b);

    public static int Axis(long axis, int rank)
    {
        long a = axis < 0 ? axis + rank : axis;
        if (a < 0 || a >= rank) throw new InvalidDataException($"axis {axis} out of range for rank {rank}");
        return (int)a;
    }

    /// <summary>Numpy / ONNX multidirectional broadcast of two shapes.</summary>
    public static int[] Broadcast(int[] a, int[] b)
    {
        int r = Math.Max(a.Length, b.Length);
        var o = new int[r];
        for (int i = 0; i < r; i++)
        {
            int da = i < r - a.Length ? 1 : a[i - (r - a.Length)];
            int db = i < r - b.Length ? 1 : b[i - (r - b.Length)];
            if (da != db && da != 1 && db != 1) throw new InvalidDataException($"cannot broadcast {Text(a)} with {Text(b)}");
            o[i] = da == 1 ? db : da;
        }
        return o;
    }

    /// <summary>Element strides of <paramref name="s"/> read as <paramref name="outShape"/>: 0 along broadcast dimensions.</summary>
    public static int[] BroadcastStrides(int[] s, int[] outShape)
    {
        var st = Strides(s);
        var o = new int[outShape.Length];
        int off = outShape.Length - s.Length;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == outShape[i + off]) o[i + off] = st[i];
            else if (s[i] == 1) o[i + off] = 0;
            else throw new InvalidDataException($"cannot broadcast {Text(s)} to {Text(outShape)}");
        }
        return o;
    }
}
