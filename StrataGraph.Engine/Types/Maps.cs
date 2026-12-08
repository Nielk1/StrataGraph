using System.Numerics;

namespace StrataGraph.Engine.Types;

/// <summary>
/// A <c>W×H</c> map of fixed-length vectors, each component of a numeric element type
/// <typeparamref name="T"/>, stored row-major with the components interleaved (pixel (0,0)'s
/// components, then pixel (1,0)'s, and so on). The component count is fixed by the concrete type —
/// <see cref="Vector2D{T}"/> (2), <see cref="Vector3D{T}"/> (3) or <see cref="Vector4D{T}"/> (4) — while the
/// element type is the generic argument, so one family covers them all: <c>Vector3D&lt;float&gt;</c> is a
/// 3-component Float32 map (e.g. vertex normals), <c>Vector3D&lt;byte&gt;</c> an RGB8 map, and
/// <c>Vector4D&lt;byte&gt;</c> / <c>Vector4D&lt;float&gt;</c> the RGBA variants.
/// </summary>
public abstract record VectorMap<T> where T : struct, INumber<T>
{
    /// <summary>Number of columns (vectors along X).</summary>
    public int W { get; }

    /// <summary>Number of rows (vectors along Y).</summary>
    public int H { get; }

    /// <summary>Components per vector (fixed by the concrete type: 2, 3 or 4).</summary>
    public int Components { get; }

    /// <summary>The raw component data, row-major, exactly <c>W*H*Components</c> elements.</summary>
    public T[] Data { get; }

    /// <summary>Total number of stored elements (<c>W*H*Components</c>).</summary>
    public long Length => (long)W * H * Components;

    /// <summary>Creates a map, validating that <paramref name="data"/> holds exactly <c>w*h*components</c> elements.</summary>
    protected VectorMap(int w, int h, int components, T[] data)
    {
        W = w < 0 ? throw new ArgumentOutOfRangeException(nameof(w), w, "W must be non-negative.") : w;
        H = h < 0 ? throw new ArgumentOutOfRangeException(nameof(h), h, "H must be non-negative.") : h;
        Components = components is < 2 or > 4 ? throw new ArgumentOutOfRangeException(nameof(components), components, "A vector map has 2, 3 or 4 components.") : components;
        Data = data ?? throw new ArgumentNullException(nameof(data));
        if (Data.Length != (long)W * H * Components)
            throw new ArgumentException($"Data length {Data.Length} does not match W*H*Components ({(long)W * H * Components}).", nameof(data));
    }

    /// <summary>The <paramref name="component"/>-th component of pixel (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public T At(int x, int y, int component)
    {
        if (x < 0 || x >= W)
            throw new ArgumentOutOfRangeException(nameof(x), x, $"x must be in [0, {W}).");
        if (y < 0 || y >= H)
            throw new ArgumentOutOfRangeException(nameof(y), y, $"y must be in [0, {H}).");
        if (component < 0 || component >= Components)
            throw new ArgumentOutOfRangeException(nameof(component), component, $"component must be in [0, {Components}).");
        return Data[(y * W + x) * Components + component];
    }

    /// <summary>Extracts one component across every pixel into an <c>H×W</c> 2D map.</summary>
    public T[,] GetChannel(int component)
    {
        if (component < 0 || component >= Components)
            throw new ArgumentOutOfRangeException(nameof(component), component, $"The map has {Components} components.");
        var channel = new T[H, W];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                channel[y, x] = At(x, y, component);
        return channel;
    }
}

/// <summary>A <c>W×H</c> map of 2-component vectors of <typeparamref name="T"/> (e.g. UV, RG). Row-major.</summary>
public sealed record Vector2D<T> : VectorMap<T> where T : struct, INumber<T>
{
    public Vector2D(int w, int h, T[] data) : base(w, h, 2, data) { }
}

/// <summary>A <c>W×H</c> map of 3-component vectors of <typeparamref name="T"/> (e.g. RGB, XYZ normals). Row-major.</summary>
public sealed record Vector3D<T> : VectorMap<T> where T : struct, INumber<T>
{
    public Vector3D(int w, int h, T[] data) : base(w, h, 3, data) { }
}

/// <summary>A <c>W×H</c> map of 4-component vectors of <typeparamref name="T"/> (e.g. RGBA). Row-major.</summary>
public sealed record Vector4D<T> : VectorMap<T> where T : struct, INumber<T>
{
    public Vector4D(int w, int h, T[] data) : base(w, h, 4, data) { }
}

/// <summary>
/// A rendered 8-bit image. Formats: "gray8" (W*H pixels), "rgb24" (W*H*3, R,G,B per pixel) or
/// "rgba32" (W*H*4, R,G,B,A per pixel). UI-agnostic on purpose: WPF can wrap it in a
/// BitmapSource, the CLI can write it as PAM/PNG.
/// </summary>
public sealed record ImageMap8
{
    public int W { get; }
    public int H { get; }
    public byte[] Pixels { get; }
    public string Format { get; }

    public ImageMap8(int w, int h, byte[] pixels, string format)
    {
        W = w;
        H = h;
        Pixels = pixels ?? throw new ArgumentNullException(nameof(pixels));
        Format = format ?? throw new ArgumentNullException(nameof(format));
        var expected = Format switch
        {
            "rgb24" => (long)W * H * 3,
            "rgba32" => (long)W * H * 4,
            _ => (long)W * H, // "gray8" (or anything the engine treats as 1 byte/pixel)
        };
        if (Pixels.Length != expected)
            throw new ArgumentException($"Pixels length {Pixels.Length} does not match the '{Format}' layout ({expected}).", nameof(pixels));
    }
}

