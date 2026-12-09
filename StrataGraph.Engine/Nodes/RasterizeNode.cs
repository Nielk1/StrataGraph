using System.Numerics;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>Color ramp used by the rasterize node.</summary>
public enum PreviewColorMode
{
    /// <summary>Black -> white.</summary>
    Greyscale,

    /// <summary>Hue wheel (0..360 degrees).</summary>
    Hue,
}

/// <summary>Renders one channel of a numeric 2D array as an 8-bit image (an <see cref="ImageMap8"/>).</summary>
public sealed class RasterizeNode<T> : Node where T : struct, INumber<T>
{
    internal RasterizeNode(NodeType type) : base(type) { }

    // "Auto" detection compares against the slot defaults â€” the type's own MinValue/MaxValue
    // (INumber<T> carries no bounds; see NumberMinMax for how they're obtained).
    private static readonly T TypeMin = NumberMinMax.Min<T>();
    private static readonly T TypeMax = NumberMinMax.Max<T>();

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // A null value (e.g. the unused height branch of a TER Import) means "no data": emit a null
        // image rather than aborting the run, so a Coalesce node can pick the branch that has data.
        if (!ctx.TryGetInput<T[,]>("value", out var array) || array is null)
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["image"] = null });

        // min/max share the array's element type. Left at their defaults â€” the type's own
        // MinValue/MaxValue â€” they mean "auto": use the data's actual range. Any other pair is
        // taken literally (a degenerate max <= min, e.g. 0/0, is also read as "auto").
        // They may be null when an upstream Extents node had no data â€” treat that as "auto" too.
        var hasMin = ctx.TryGetInput<T>("min", out var min);
        var hasMax = ctx.TryGetInput<T>("max", out var max);
        if (!hasMin || !hasMax || max <= min || (min == TypeMin && max == TypeMax))
            (min, max) = RangeOf(array);

        double minD = Convert.ToDouble(min);
        double maxD = Convert.ToDouble(max);
        if (maxD <= minD)
            maxD = minD + 1;
        double range = maxD - minD;

        var mode = ctx.GetInput<PreviewColorMode>("colorMode");

        int rows = array.GetLength(0), cols = array.GetLength(1);
        var isHue = mode == PreviewColorMode.Hue;
        var pixels = isHue ? new byte[cols * rows * 3] : new byte[cols * rows];

        for (int y = 0; y < rows; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 0; x < cols; x++)
            {
                double value = Convert.ToDouble(array[y, x]);
                double t = Math.Clamp((value - minD) / range, 0.0, 1.0);
                if (isHue)
                {
                    HslToRgb(t * 360.0, 1.0, 0.5, out var r, out var g, out var b);
                    int i = (y * cols + x) * 3;
                    pixels[i] = r;
                    pixels[i + 1] = g;
                    pixels[i + 2] = b;
                }
                else
                {
                    pixels[y * cols + x] = (byte)Math.Clamp(t * 255, 0, 255);
                }
            }
        }

        var image = isHue
            ? new ImageMap8(cols, rows, pixels, "rgb24")
            : new ImageMap8(cols, rows, pixels, "gray8");
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["image"] = image });
    }

    private static (T Min, T Max) RangeOf(T[,] array)
    {
        if (array.Length == 0)
            return (T.Zero, T.One);
        T min = array[0, 0];
        T max = array[0, 0];
        for (int y = 0; y < array.GetLength(0); y++)
            for (int x = 0; x < array.GetLength(1); x++)
            {
                T v = array[y, x];
                if (v < min) min = v;
                if (v > max) max = v;
            }
        return (min, max);
    }

    private static void HslToRgb(double h, double s, double l, out byte r, out byte g, out byte b)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double x = c * (1 - Math.Abs((h / 60) % 2 - 1));
        double m = l - c / 2;
        double rr, gg, bb;
        if (h < 60) { rr = c; gg = x; bb = 0; }
        else if (h < 120) { rr = x; gg = c; bb = 0; }
        else if (h < 180) { rr = 0; gg = c; bb = x; }
        else if (h < 240) { rr = 0; gg = x; bb = c; }
        else if (h < 300) { rr = x; gg = 0; bb = c; }
        else { rr = c; gg = 0; bb = x; }
        r = (byte)((rr + m) * 255);
        g = (byte)((gg + m) * 255);
        b = (byte)((bb + m) * 255);
    }
}

/// <summary>The type of a <see cref="RasterizeNode{T}"/> for numeric element type <typeparamref name="T"/>.</summary>
public sealed class RasterizeNodeType<T> : NodeType where T : struct, INumber<T>
{
    public RasterizeNodeType(string id) : base(id) { }

    // INumber<T> carries no bounds; the type's own static MinValue/MaxValue are read once
    // (fault-tolerant reflection, see NumberMinMax) and used as the min/max slot defaults.
    private static readonly T TypeMin = NumberMinMax.Min<T>();
    private static readonly T TypeMax = NumberMinMax.Max<T>();

    public override string Name => $"Rasterize ({TypeDisplay.Name(typeof(T))})";
    public override string? Description => "Renders a 2D numeric array as an 8-bit image (ImageMap8) for previewing or saving.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("value", typeof(T[,]), "A 2D numeric array to render."),
        new PortSpec("min", typeof(T), TypeMin, new NumberEditor(), "Display minimum (its default, the type's MinValue, = auto: the range is derived from the data itself)."),
        new PortSpec("max", typeof(T), TypeMax, new NumberEditor(), "Display maximum (its default, the type's MaxValue, = auto: the range is derived from the data itself)."),
        new PortSpec("colorMode", typeof(PreviewColorMode), PreviewColorMode.Greyscale, new EnumEditor(), "Color ramp used for the render."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("image", typeof(ImageMap8), "The rendered 8-bit image."),
    };

    public override Node Create() => new RasterizeNode<T>(this);
}

/// <summary>Creates <see cref="RasterizeNodeType{T}"/> variants for element types at run time.</summary>
public static class RasterizeNodeTypes
{
    /// <summary>Creates the Rasterize node type for a rasterizable element type, keeping the established id scheme ("rasterize." + short name).</summary>
    public static NodeType For(Type element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        var id = "rasterize." + (StandardNodes.RasterizeShortName(element)
            ?? throw new ArgumentException($"No Rasterize node for element type '{element.Name}'.", nameof(element)));
        if (element == typeof(Int8)) return new RasterizeNodeType<Int8>(id);
        if (element == typeof(Int16)) return new RasterizeNodeType<Int16>(id);
        if (element == typeof(Int32)) return new RasterizeNodeType<Int32>(id);
        if (element == typeof(UInt8)) return new RasterizeNodeType<UInt8>(id);
        if (element == typeof(UInt32)) return new RasterizeNodeType<UInt32>(id);
        if (element == typeof(UInt4)) return new RasterizeNodeType<UInt4>(id);
        if (element == typeof(float)) return new RasterizeNodeType<float>(id);
        if (element == typeof(double)) return new RasterizeNodeType<double>(id);
        throw new ArgumentException($"No Rasterize node for element type '{element.Name}'.", nameof(element));
    }
}

/// <summary>
/// Shared channel math for the RGB/RGBA rasterizers: resolving the display range and normalizing
/// a channel to 0-255 bytes.
/// </summary>
internal static class RasterizeChannelMath
{
    /// <summary>
    /// The shared display range over <paramref name="channels"/>: the given (min, max) when that is
    /// a usable explicit range; otherwise "auto" — the range spanning every channel's data (used
    /// when min/max are absent, max &lt;= min, or left at the type's own MinValue/MaxValue).
    /// </summary>
    public static (double Min, double Range) Resolve<T>(IReadOnlyList<T[,]> channels, T min, T max, bool hasMin, bool hasMax)
        where T : struct, INumber<T>
    {
        if (hasMin && hasMax && max > min && !(min == NumberMinMax.Min<T>() && max == NumberMinMax.Max<T>()))
        {
            double lo = Convert.ToDouble(min);
            return (lo, Convert.ToDouble(max) - lo);
        }

        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (var channel in channels)
        {
            var e = channel.GetEnumerator();
            while (e.MoveNext())
            {
                double v = Convert.ToDouble(e.Current!);
                if (v < low) low = v;
                if (v > high) high = v;
            }
            (e as IDisposable)?.Dispose();
        }
        if (low == double.PositiveInfinity) (low, high) = (0, 1);
        if (high <= low) high = low + 1;
        return (low, high - low);
    }

    /// <summary>Normalizes one channel's values to 0-255 bytes, row-major (the enumeration order of a 2D array).</summary>
    public static byte[] ToBytes<T>(T[,] channel, double min, double range, CancellationToken cancellation)
        where T : struct, INumber<T>
    {
        var pixels = new byte[channel.Length];
        var e = channel.GetEnumerator();
        try
        {
            for (int i = 0; i < pixels.Length; i++)
            {
                if ((i & 0x3FF) == 0)
                    cancellation.ThrowIfCancellationRequested();
                e.MoveNext();
                double t = (Convert.ToDouble(e.Current!) - min) / range;
                pixels[i] = (byte)Math.Clamp(t * 255, 0, 255);
            }
        }
        finally
        {
            (e as IDisposable)?.Dispose();
        }
        return pixels;
    }
}

/// <summary>
/// Renders three 2D channels of element type <typeparamref name="T"/> as one 8-bit RGB image (an
/// <see cref="ImageMap8"/>, "rgb24"): each channel is normalized by the shared display range (its
/// min/max, or auto across all three channels) and written as R, G, B bytes per pixel.
/// </summary>
public sealed class RasterizeRgb24Node<T> : Node where T : struct, INumber<T>
{
    internal RasterizeRgb24Node(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // A missing channel means "no data": emit a null image rather than aborting the run,
        // so a Coalesce node can pick the branch that has data.
        if (!ctx.TryGetInput<T[,]>("r", out var r) || !ctx.TryGetInput<T[,]>("g", out var g) ||
            !ctx.TryGetInput<T[,]>("b", out var b))
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["image"] = null });

        if (r.GetLength(0) != g.GetLength(0) || r.GetLength(1) != g.GetLength(1) ||
            r.GetLength(0) != b.GetLength(0) || r.GetLength(1) != b.GetLength(1))
            throw new NodeConfigurationException(this, "'r', 'g' and 'b' must be the same size.");

        var hasMin = ctx.TryGetInput<T>("min", out var min);
        var hasMax = ctx.TryGetInput<T>("max", out var max);
        var (minD, range) = RasterizeChannelMath.Resolve(new[] { r, g, b }, min, max, hasMin, hasMax);

        int rows = r.GetLength(0), cols = r.GetLength(1);
        var rPx = RasterizeChannelMath.ToBytes(r, minD, range, cancellation);
        var gPx = RasterizeChannelMath.ToBytes(g, minD, range, cancellation);
        var bPx = RasterizeChannelMath.ToBytes(b, minD, range, cancellation);

        var pixels = new byte[cols * rows * 3];
        int i = 0;
        for (int p = 0; p < rPx.Length; p++)
        {
            pixels[i++] = rPx[p];
            pixels[i++] = gPx[p];
            pixels[i++] = bPx[p];
        }

        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["image"] = new ImageMap8(cols, rows, pixels, "rgb24") });
    }
}
/// <summary>The "rasterize.rgb24.X" node type: three X channels -> one 8-bit RGB24 image.</summary>
public sealed class RasterizeRgb24NodeType<T> : NodeType where T : struct, INumber<T>
{
    public RasterizeRgb24NodeType(string id) : base(id) { }

    // min/max defaults: floats default to the 0..1 range (a color/normalized range); integral
    // types default to their own MinValue/MaxValue, which the node reads as "auto" (data range).
    private static readonly bool IsFloatingPoint = typeof(T) == typeof(float) || typeof(T) == typeof(double);
    private static T MinDefault => IsFloatingPoint ? (T)(object)T.Zero : NumberMinMax.Min<T>();
    private static T MaxDefault => IsFloatingPoint ? (T)(object)T.One : NumberMinMax.Max<T>();

    public override string Name => $"Rasterize RGB24 ({TypeDisplay.Name(typeof(T))})";
    public override string? Description =>
        "Renders three 2D channels of this element type as one 8-bit RGB image (ImageMap8, 'rgb24').";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("r", typeof(T[,]), "Red channel."),
        new PortSpec("g", typeof(T[,]), "Green channel."),
        new PortSpec("b", typeof(T[,]), "Blue channel."),
        new PortSpec("min", typeof(T), MinDefault, new NumberEditor(),
            "Shared display minimum (floats default to 0, a 0..1 range; integral types default to their MinValue/MaxValue pair, or max <= min, which means auto: the range spans the data itself)."),
        new PortSpec("max", typeof(T), MaxDefault, new NumberEditor(),
            "Shared display maximum (floats default to 1, a 0..1 range; integral types default to their MinValue/MaxValue pair, or max <= min, which means auto: the range spans the data itself)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("image", typeof(ImageMap8), "The rendered 8-bit RGB image."),
    };

    public override Node Create() => new RasterizeRgb24Node<T>(this);
}

/// <summary>Creates <see cref="RasterizeRgb24NodeType{T}"/> variants for element types at run time.</summary>
public static class RasterizeRgb24NodeTypes
{
    /// <summary>Creates the RGB24 rasterizer for a rasterizable element type ("rasterize.rgb24." + short name).</summary>
    public static NodeType For(Type element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        var id = "rasterize.rgb24." + (StandardNodes.RasterizeShortName(element)
            ?? throw new ArgumentException($"No Rasterize RGB24 node for element type '{element.Name}'.", nameof(element)));
        if (element == typeof(Int8)) return new RasterizeRgb24NodeType<Int8>(id);
        if (element == typeof(Int16)) return new RasterizeRgb24NodeType<Int16>(id);
        if (element == typeof(Int32)) return new RasterizeRgb24NodeType<Int32>(id);
        if (element == typeof(UInt8)) return new RasterizeRgb24NodeType<UInt8>(id);
        if (element == typeof(UInt32)) return new RasterizeRgb24NodeType<UInt32>(id);
        if (element == typeof(UInt4)) return new RasterizeRgb24NodeType<UInt4>(id);
        if (element == typeof(float)) return new RasterizeRgb24NodeType<float>(id);
        if (element == typeof(double)) return new RasterizeRgb24NodeType<double>(id);
        throw new ArgumentException($"No Rasterize RGB24 node for element type '{element.Name}'.", nameof(element));
    }
}
/// <summary>
/// Renders four 2D channels of element type <typeparamref name="T"/> as one 8-bit RGBA image (an
/// <see cref="ImageMap8"/>, "rgba32"): each channel is normalized by the shared display range (its
/// min/max, or auto across all four channels) and written as R, G, B, A bytes per pixel.
/// </summary>
public sealed class RasterizeRgba32Node<T> : Node where T : struct, INumber<T>
{
    internal RasterizeRgba32Node(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // A missing channel means "no data": emit a null image rather than aborting the run,
        // so a Coalesce node can pick the branch that has data.
        if (!ctx.TryGetInput<T[,]>("r", out var r) || !ctx.TryGetInput<T[,]>("g", out var g) ||
            !ctx.TryGetInput<T[,]>("b", out var b) || !ctx.TryGetInput<T[,]>("a", out var a))
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["image"] = null });

        if (r.GetLength(0) != g.GetLength(0) || r.GetLength(1) != g.GetLength(1) ||
            r.GetLength(0) != b.GetLength(0) || r.GetLength(1) != b.GetLength(1) ||
            r.GetLength(0) != a.GetLength(0) || r.GetLength(1) != a.GetLength(1))
            throw new NodeConfigurationException(this, "'r', 'g', 'b' and 'a' must be the same size.");

        var hasMin = ctx.TryGetInput<T>("min", out var min);
        var hasMax = ctx.TryGetInput<T>("max", out var max);
        var (minD, range) = RasterizeChannelMath.Resolve(new[] { r, g, b, a }, min, max, hasMin, hasMax);

        int rows = r.GetLength(0), cols = r.GetLength(1);
        var rPx = RasterizeChannelMath.ToBytes(r, minD, range, cancellation);
        var gPx = RasterizeChannelMath.ToBytes(g, minD, range, cancellation);
        var bPx = RasterizeChannelMath.ToBytes(b, minD, range, cancellation);
        var aPx = RasterizeChannelMath.ToBytes(a, minD, range, cancellation);

        var pixels = new byte[cols * rows * 4];
        int i = 0;
        for (int p = 0; p < rPx.Length; p++)
        {
            pixels[i++] = rPx[p];
            pixels[i++] = gPx[p];
            pixels[i++] = bPx[p];
            pixels[i++] = aPx[p];
        }

        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["image"] = new ImageMap8(cols, rows, pixels, "rgba32") });
    }
}
/// <summary>The "rasterize.rgba32.X" node type: four X channels -> one 8-bit RGBA32 image.</summary>
public sealed class RasterizeRgba32NodeType<T> : NodeType where T : struct, INumber<T>
{
    public RasterizeRgba32NodeType(string id) : base(id) { }

    // min/max defaults: floats default to the 0..1 range (a color/normalized range); integral
    // types default to their own MinValue/MaxValue, which the node reads as "auto" (data range).
    private static readonly bool IsFloatingPoint = typeof(T) == typeof(float) || typeof(T) == typeof(double);
    private static T MinDefault => IsFloatingPoint ? (T)(object)T.Zero : NumberMinMax.Min<T>();
    private static T MaxDefault => IsFloatingPoint ? (T)(object)T.One : NumberMinMax.Max<T>();

    public override string Name => $"Rasterize RGBA32 ({TypeDisplay.Name(typeof(T))})";
    public override string? Description =>
        "Renders four 2D channels of this element type as one 8-bit RGBA image (ImageMap8, 'rgba32').";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("r", typeof(T[,]), "Red channel."),
        new PortSpec("g", typeof(T[,]), "Green channel."),
        new PortSpec("b", typeof(T[,]), "Blue channel."),
        new PortSpec("a", typeof(T[,]), "Alpha channel."),
        new PortSpec("min", typeof(T), MinDefault, new NumberEditor(),
            "Shared display minimum (floats default to 0, a 0..1 range; integral types default to their MinValue/MaxValue pair, or max <= min, which means auto: the range spans the data itself)."),
        new PortSpec("max", typeof(T), MaxDefault, new NumberEditor(),
            "Shared display maximum (floats default to 1, a 0..1 range; integral types default to their MinValue/MaxValue pair, or max <= min, which means auto: the range spans the data itself)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("image", typeof(ImageMap8), "The rendered 8-bit RGBA image."),
    };

    public override Node Create() => new RasterizeRgba32Node<T>(this);
}

/// <summary>Creates <see cref="RasterizeRgba32NodeType{T}"/> variants for element types at run time.</summary>
public static class RasterizeRgba32NodeTypes
{
    /// <summary>Creates the RGBA32 rasterizer for a rasterizable element type ("rasterize.rgba32." + short name).</summary>
    public static NodeType For(Type element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        var id = "rasterize.rgba32." + (StandardNodes.RasterizeShortName(element)
            ?? throw new ArgumentException($"No Rasterize RGBA32 node for element type '{element.Name}'.", nameof(element)));
        if (element == typeof(Int8)) return new RasterizeRgba32NodeType<Int8>(id);
        if (element == typeof(Int16)) return new RasterizeRgba32NodeType<Int16>(id);
        if (element == typeof(Int32)) return new RasterizeRgba32NodeType<Int32>(id);
        if (element == typeof(UInt8)) return new RasterizeRgba32NodeType<UInt8>(id);
        if (element == typeof(UInt32)) return new RasterizeRgba32NodeType<UInt32>(id);
        if (element == typeof(UInt4)) return new RasterizeRgba32NodeType<UInt4>(id);
        if (element == typeof(float)) return new RasterizeRgba32NodeType<float>(id);
        if (element == typeof(double)) return new RasterizeRgba32NodeType<double>(id);
        throw new ArgumentException($"No Rasterize RGBA32 node for element type '{element.Name}'.", nameof(element));
    }
}

/// <summary>
/// The node-registration factory for Rasterize nodes: a scalar, an RGB24 and an RGBA32 rasterizer are
/// emitted for every in-use element type the engine can render (see <see cref="NodeRegistrationAttribute"/>).
/// </summary>
public static class RasterizeNodeRegistration
{
    /// <summary>Whether a rasterizer can be built for this element type.</summary>
    public static bool Supports(Type element) => element is not null && (
        element == typeof(Int8) || element == typeof(Int16) || element == typeof(Int32)
        || element == typeof(UInt8) || element == typeof(UInt32) || element == typeof(UInt4)
        || element == typeof(float) || element == typeof(double));

    [NodeRegistration]
    public static IEnumerable<NodeType> Register(ISet<string> existingIds, Type[] inputTypes, Type[] outputTypes)
    {
        foreach (var element in inputTypes.Concat(outputTypes).Distinct())
        {
            if (!Supports(element)) continue;
            foreach (var nodeType in new NodeType[]
            {
                RasterizeNodeTypes.For(element),
                RasterizeRgb24NodeTypes.For(element),
                RasterizeRgba32NodeTypes.For(element),
            })
                if (!existingIds.Contains(nodeType.Id))
                    yield return nodeType;
        }
    }
}
