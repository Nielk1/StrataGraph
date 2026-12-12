namespace StrataGraph.Engine.Types;

/// <summary>
/// A fixed-count vector of components of type <typeparamref name="T"/>. A vector is the *element* of
/// a 2D field: a colour map is an <c>IPlugField2D&lt;Vector3D&lt;byte&gt;&gt;</c> — a 2D grid of
/// three-byte vectors — not a 3D array of bytes. <see cref="Count"/> is the component count and
/// components are addressed 0-based (settable, so a compose node can weave channels back together).
/// </summary>
public interface IVector<T>
{
    /// <summary>Number of components (2, 3 or 4).</summary>
    int Count { get; }

    /// <summary>The 0-based component; gettable to read a channel and settable to build a vector.</summary>
    T this[int index] { get; set; }
}

/// <summary>A 2-component vector of <typeparamref name="T"/> (e.g. <c>Vector2D&lt;byte&gt;</c> = a pair of bytes).</summary>
public struct Vector2D<T> : IVector<T>, IEquatable<Vector2D<T>> where T : struct
{
    private T _x, _y;

    public Vector2D(T x, T y) { _x = x; _y = y; }

    /// <summary>Component 0 (x).</summary>
    public T X => _x;

    /// <summary>Component 1 (y).</summary>
    public T Y => _y;

    /// <inheritdoc/>
    public int Count => 2;

    /// <inheritdoc/>
    public T this[int index]
    {
        get => index switch
        {
            0 => _x,
            1 => _y,
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, "A Vector2D has two components (0..1)."),
        };
        set
        {
            switch (index)
            {
                case 0: _x = value; break;
                case 1: _y = value; break;
                default: throw new ArgumentOutOfRangeException(nameof(index), index, "A Vector2D has two components (0..1).");
            }
        }
    }

    /// <summary>Decomposes into the two components.</summary>
    public void Deconstruct(out T x, out T y) { x = _x; y = _y; }

    /// <inheritdoc/>
    public bool Equals(Vector2D<T> other) =>
        EqualityComparer<T>.Default.Equals(_x, other._x) && EqualityComparer<T>.Default.Equals(_y, other._y);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Vector2D<T> other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = EqualityComparer<T>.Default.GetHashCode(_x);
        return hash * 397 ^ EqualityComparer<T>.Default.GetHashCode(_y);
    }

    public static bool operator ==(Vector2D<T> a, Vector2D<T> b) => a.Equals(b);
    public static bool operator !=(Vector2D<T> a, Vector2D<T> b) => !a.Equals(b);

    public override string ToString() => $"({_x}, {_y})";
}

/// <summary>A 3-component vector of <typeparamref name="T"/> (e.g. <c>Vector3D&lt;byte&gt;</c> = an RGB colour, <c>Vector3D&lt;float&gt;</c> = a normal).</summary>
public struct Vector3D<T> : IVector<T>, IEquatable<Vector3D<T>> where T : struct
{
    private T _x, _y, _z;

    public Vector3D(T x, T y, T z) { _x = x; _y = y; _z = z; }

    /// <summary>Component 0 (x).</summary>
    public T X => _x;

    /// <summary>Component 1 (y).</summary>
    public T Y => _y;

    /// <summary>Component 2 (z).</summary>
    public T Z => _z;

    /// <inheritdoc/>
    public int Count => 3;

    /// <inheritdoc/>
    public T this[int index]
    {
        get => index switch
        {
            0 => _x,
            1 => _y,
            2 => _z,
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, "A Vector3D has three components (0..2)."),
        };
        set
        {
            switch (index)
            {
                case 0: _x = value; break;
                case 1: _y = value; break;
                case 2: _z = value; break;
                default: throw new ArgumentOutOfRangeException(nameof(index), index, "A Vector3D has three components (0..2).");
            }
        }
    }

    /// <summary>Decomposes into the three components.</summary>
    public void Deconstruct(out T x, out T y, out T z) { x = _x; y = _y; z = _z; }

    /// <inheritdoc/>
    public bool Equals(Vector3D<T> other) =>
        EqualityComparer<T>.Default.Equals(_x, other._x)
        && EqualityComparer<T>.Default.Equals(_y, other._y)
        && EqualityComparer<T>.Default.Equals(_z, other._z);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Vector3D<T> other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = EqualityComparer<T>.Default.GetHashCode(_x);
        hash = hash * 397 ^ EqualityComparer<T>.Default.GetHashCode(_y);
        return hash * 397 ^ EqualityComparer<T>.Default.GetHashCode(_z);
    }

    public static bool operator ==(Vector3D<T> a, Vector3D<T> b) => a.Equals(b);
    public static bool operator !=(Vector3D<T> a, Vector3D<T> b) => !a.Equals(b);

    public override string ToString() => $"({_x}, {_y}, {_z})";
}
/// <summary>A 4-component vector of <typeparamref name="T"/> (e.g. <c>Vector4D&lt;byte&gt;</c> = an RGBA colour).</summary>
public struct Vector4D<T> : IVector<T>, IEquatable<Vector4D<T>> where T : struct
{
    private T _x, _y, _z, _w;

    public Vector4D(T x, T y, T z, T w) { _x = x; _y = y; _z = z; _w = w; }

    /// <summary>Component 0 (x).</summary>
    public T X => _x;

    /// <summary>Component 1 (y).</summary>
    public T Y => _y;

    /// <summary>Component 2 (z).</summary>
    public T Z => _z;

    /// <summary>Component 3 (w).</summary>
    public T W => _w;

    /// <inheritdoc/>
    public int Count => 4;

    /// <inheritdoc/>
    public T this[int index]
    {
        get => index switch
        {
            0 => _x,
            1 => _y,
            2 => _z,
            3 => _w,
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, "A Vector4D has four components (0..3)."),
        };
        set
        {
            switch (index)
            {
                case 0: _x = value; break;
                case 1: _y = value; break;
                case 2: _z = value; break;
                case 3: _w = value; break;
                default: throw new ArgumentOutOfRangeException(nameof(index), index, "A Vector4D has four components (0..3).");
            }
        }
    }

    /// <summary>Decomposes into the four components.</summary>
    public void Deconstruct(out T x, out T y, out T z, out T w) { x = _x; y = _y; z = _z; w = _w; }

    /// <inheritdoc/>
    public bool Equals(Vector4D<T> other) =>
        EqualityComparer<T>.Default.Equals(_x, other._x)
        && EqualityComparer<T>.Default.Equals(_y, other._y)
        && EqualityComparer<T>.Default.Equals(_z, other._z)
        && EqualityComparer<T>.Default.Equals(_w, other._w);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Vector4D<T> other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = EqualityComparer<T>.Default.GetHashCode(_x);
        hash = hash * 397 ^ EqualityComparer<T>.Default.GetHashCode(_y);
        hash = hash * 397 ^ EqualityComparer<T>.Default.GetHashCode(_z);
        return hash * 397 ^ EqualityComparer<T>.Default.GetHashCode(_w);
    }

    public static bool operator ==(Vector4D<T> a, Vector4D<T> b) => a.Equals(b);
    public static bool operator !=(Vector4D<T> a, Vector4D<T> b) => !a.Equals(b);

    public override string ToString() => $"({_x}, {_y}, {_z}, {_w})";
}

