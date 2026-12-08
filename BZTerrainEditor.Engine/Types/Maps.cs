namespace BZTerrainEditor.Engine.Types;

/// <summary>Flattened 24-bit RGB vertex map (row-major, 3 bytes per pixel).</summary>
public sealed record ColorMapRgb24
{
    public int W { get; }
    public int H { get; }
    public byte[] Rgb { get; }

    public ColorMapRgb24(int w, int h, byte[] rgb)
    {
        W = w;
        H = h;
        Rgb = rgb ?? throw new ArgumentNullException(nameof(rgb));
        if (Rgb.Length != (long)W * H * 3)
            throw new ArgumentException($"Rgb length {Rgb.Length} does not match W*H*3 ({(long)W * H * 3}).", nameof(rgb));
    }
}

/// <summary>
/// A flattened 3-component Float32 vector map (row-major, 3 floats per pixel) — e.g. a per-vertex
/// RGB color or normal (R=X, G=Y, B=Z). Each pixel's components are stored R, G, B in order.
/// </summary>
public sealed record Vector3F32
{
    public int W { get; }
    public int H { get; }
    public float[] Rgb { get; }

    public Vector3F32(int w, int h, float[] rgb)
    {
        W = w;
        H = h;
        Rgb = rgb ?? throw new ArgumentNullException(nameof(rgb));
        if (Rgb.Length != (long)W * H * 3)
            throw new ArgumentException($"Rgb length {Rgb.Length} does not match W*H*3 ({(long)W * H * 3}).", nameof(rgb));
    }
}

/// <summary>Flattened 32-bit RGBA vertex map (row-major, 4 bytes per pixel).</summary>
public sealed record ColorMapRgba32
{
    public int W { get; }
    public int H { get; }
    public byte[] Rgba { get; }

    public ColorMapRgba32(int w, int h, byte[] rgba)
    {
        W = w;
        H = h;
        Rgba = rgba ?? throw new ArgumentNullException(nameof(rgba));
        if (Rgba.Length != (long)W * H * 4)
            throw new ArgumentException($"Rgba length {Rgba.Length} does not match W*H*4 ({(long)W * H * 4}).", nameof(rgba));
    }
}

/// <summary>Flattened 32-bit-float-per-channel RGBA vertex map (row-major, 4 floats per pixel).</summary>
public sealed record ColorMapRgbaF32
{
    public int W { get; }
    public int H { get; }
    public float[] Rgba { get; }

    public ColorMapRgbaF32(int w, int h, float[] rgba)
    {
        W = w;
        H = h;
        Rgba = rgba ?? throw new ArgumentNullException(nameof(rgba));
        if (Rgba.Length != (long)W * H * 4)
            throw new ArgumentException($"Rgba length {Rgba.Length} does not match W*H*4 ({(long)W * H * 4}).", nameof(rgba));
    }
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

