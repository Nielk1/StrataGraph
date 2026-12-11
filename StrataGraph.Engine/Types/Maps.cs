namespace StrataGraph.Engine.Types;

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

