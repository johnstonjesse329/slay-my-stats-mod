using System.Runtime.InteropServices;

namespace SlayMyStats.SlayMyStatsCode.BotNet.Graph;

/// <summary>The element types the six networks use. Bool is one byte, 0 or 1.</summary>
public enum DType { Float, Int64, Int32, Int16, UInt8, Bool }

public static class DTypes
{
    public static int Size(DType t) => t switch
    {
        DType.Float or DType.Int32 => 4,
        DType.Int64 => 8,
        DType.Int16 => 2,
        _ => 1
    };

    /// <summary>The ONNX TensorProto name as graph.json writes it.</summary>
    public static string Name(DType t) => t switch
    {
        DType.Float => "FLOAT", DType.Int64 => "INT64", DType.Int32 => "INT32",
        DType.Int16 => "INT16", DType.UInt8 => "UINT8", _ => "BOOL"
    };

    /// <summary>The TensorProto enum value a Cast's <c>to</c> attribute carries.</summary>
    public static DType FromOnnx(long code) => code switch
    {
        1 => DType.Float, 2 => DType.UInt8, 5 => DType.Int16, 6 => DType.Int32, 7 => DType.Int64, 9 => DType.Bool,
        _ => throw new BotNetRefusedException($"graph: element type code {code} is not implemented")
    };

    public static DType Parse(string name) => name switch
    {
        "FLOAT" => DType.Float, "INT64" => DType.Int64, "INT32" => DType.Int32,
        "INT16" => DType.Int16, "UINT8" => DType.UInt8, "BOOL" => DType.Bool,
        _ => throw new BotNetRefusedException($"graph: element type {name} is not implemented")
    };
}

/// <summary>A dense tensor: element type, shape and the elements as little-endian bytes in C order. Tensors are never changed after an op made them, so a
/// reshape can share the bytes of its input.</summary>
public sealed class Tensor
{
    public DType Type { get; }
    public int[] Shape { get; }
    public byte[] Data { get; }
    public int Count { get; }

    public Tensor(DType type, int[] shape, byte[] data)
    {
        Type = type;
        Shape = shape;
        Count = Shapes.Count(shape);
        if (data.Length != (long)Count * DTypes.Size(type))
            throw new InvalidDataException($"tensor {DTypes.Name(type)}{Shapes.Text(shape)}: {data.Length} bytes");
        Data = data;
    }

    public static Tensor Alloc(DType type, int[] shape) => new(type, shape, new byte[(long)Shapes.Count(shape) * DTypes.Size(type)]);

    public int Rank => Shape.Length;
    public Span<float> F => MemoryMarshal.Cast<byte, float>(Data.AsSpan());
    public Span<long> L => MemoryMarshal.Cast<byte, long>(Data.AsSpan());
    public Span<int> I => MemoryMarshal.Cast<byte, int>(Data.AsSpan());
    public Span<short> S => MemoryMarshal.Cast<byte, short>(Data.AsSpan());
    public Span<byte> U => Data.AsSpan();
    public Span<bool> B => MemoryMarshal.Cast<byte, bool>(Data.AsSpan());
    public Span<T> As<T>() where T : unmanaged => MemoryMarshal.Cast<byte, T>(Data.AsSpan());

    /// <summary>Same bytes, another shape (same element count).</summary>
    public Tensor Reshaped(int[] shape) => new(Type, shape, Data);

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
