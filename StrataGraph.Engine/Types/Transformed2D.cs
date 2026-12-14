namespace StrataGraph.Engine.Types;

/// <summary>
/// A read-only view of a 2D field under a coordinate remap (axis flip, rotate-180, or swap).
/// Zero-copy, lazy, element-agnostic (works for any <typeparamref name="T"/>, scalar or vector).
/// Because it is an <see cref="IPlugField2D{T}"/>, the engine's type system
/// (<see cref="PlugField.TryFieldInfo"/>, <see cref="PlugField.ShapeOf"/>, <see cref="ValueConvert"/>)
/// recognises it with no registration, and any node that reads a <c>T[,]</c> from a plug connected
/// to it gets a native array with the transformation already baked in.
/// </summary>
/// <remarks>
/// All presets are O(1) index arithmetic per access (a swap is a pure exchange, a flip is a
/// single <c>N − 1 − i</c>).  No per-element math.
/// </remarks>
public sealed class Transformed2D<T> : IPlugField2D<T>
{
    private readonly IPlugField2D<T> _inner;
    private readonly Func<int, int, (int, int)> _map;   // (outY, outX) → (inY, inX)

    /// <summary>Output row count (the transformed grid's row dimension).</summary>
    public int Rows { get; }

    /// <summary>Output column count (the transformed grid's column dimension).</summary>
    public int Cols { get; }

    internal Transformed2D(IPlugField2D<T> inner, int rows, int cols, Func<int, int, (int, int)> map)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        Rows   = rows;
        Cols   = cols;
        _map   = map  ?? throw new ArgumentNullException(nameof(map));
    }

    /// <summary>The element at row <paramref name="y"/>, column <paramref name="x"/> of the transformed view.</summary>
    public T this[int y, int x]
    {
        get
        {
            var (sy, sx) = _map(y, x);
            return _inner[sy, sx];
        }
    }

    // ── presets ────────────────────────────────────────────────────────────────

    /// <summary>Invert the Y axis: row 0 becomes the last row of the source.  Shape unchanged.</summary>
    public static Transformed2D<T> FlipY(IPlugField2D<T> f)
        => new(f, f.Rows, f.Cols, (y, x) => (f.Rows - 1 - y, x));

    /// <summary>Invert the X axis: column 0 becomes the last column of the source.  Shape unchanged.</summary>
    public static Transformed2D<T> FlipX(IPlugField2D<T> f)
        => new(f, f.Rows, f.Cols, (y, x) => (y, f.Cols - 1 - x));

    /// <summary>Rotate 180°: both axes inverted.  Shape unchanged.</summary>
    public static Transformed2D<T> Rotate180(IPlugField2D<T> f)
        => new(f, f.Rows, f.Cols, (y, x) => (f.Rows - 1 - y, f.Cols - 1 - x));

    /// <summary>Transpose (swap axes): rows and columns exchange.  Output shape is <c>(f.Cols, f.Rows)</c>.</summary>
    public static Transformed2D<T> Transpose(IPlugField2D<T> f)
        => new(f, f.Cols, f.Rows, (y, x) => (x, y));

    // ── helpers ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Bakes the transformation into a fresh native <c>T[,]</c> array (top-first if this view is
    /// <see cref="FlipY"/>).  Useful when a consumer needs a contiguous array and the transformation
    /// must be materialised.
    /// </summary>
    public T[,] ToArray()
    {
        var result = new T[Rows, Cols];
        for (int y = 0; y < Rows; y++)
            for (int x = 0; x < Cols; x++)
                result[y, x] = this[y, x];
        return result;
    }

    /// <summary>Wraps a native <c>T[,]</c> as an <see cref="IPlugField2D{T}"/> then applies <see cref="FlipY"/>.</summary>
    public static Transformed2D<T> FlipYArray(T[,] data)
        => FlipY(new PlugAdapter2D<T>(data));
}
