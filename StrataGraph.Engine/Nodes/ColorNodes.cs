using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>Shared helpers for the color compose nodes (interleave channels into a row-major payload).</summary>
internal static class ColorMapChannels
{
    /// <summary>Interleaves byte channels into a row-major RGBA-style payload.</summary>
    public static byte[] Combine8(int w, int h, int stride, System.Array[] channels)
    {
        var data = new byte[w * h * stride];
        int i = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                for (int c = 0; c < channels.Length; c++)
                    data[i * stride + c] = ((byte[,])channels[c])[y, x];
                i++;
            }
        return data;
    }

    /// <summary>Interleaves float channels into a row-major RGBA-style payload.</summary>
    public static float[] Combine32(int w, int h, int stride, System.Array[] channels)
    {
        var data = new float[w * h * stride];
        int i = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                for (int c = 0; c < channels.Length; c++)
                    data[i * stride + c] = ((float[,])channels[c])[y, x];
                i++;
            }
        return data;
    }
}

/// <summary>Shared output plumbing for the color split/compose nodes.</summary>
internal static class ColorNodeOutputs
{
    public static ValueTask<IReadOnlyDictionary<string, object?>> Channels(byte[,] r, byte[,] g, byte[,] b)
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["r"] = r, ["g"] = g, ["b"] = b });

    public static ValueTask<IReadOnlyDictionary<string, object?>> Channels(float[,] r, float[,] g, float[,] b)
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["r"] = r, ["g"] = g, ["b"] = b });

    public static ValueTask<IReadOnlyDictionary<string, object?>> Channels(byte[,] r, byte[,] g, byte[,] b, byte[,] a)
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["r"] = r, ["g"] = g, ["b"] = b, ["a"] = a });

    public static ValueTask<IReadOnlyDictionary<string, object?>> Channels(float[,] r, float[,] g, float[,] b, float[,] a)
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["r"] = r, ["g"] = g, ["b"] = b, ["a"] = a });

    public static ValueTask<IReadOnlyDictionary<string, object?>> NullChannels(bool hasAlpha)
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(hasAlpha
            ? new Dictionary<string, object?>(StringComparer.Ordinal) { ["r"] = null, ["g"] = null, ["b"] = null, ["a"] = null }
            : new Dictionary<string, object?>(StringComparer.Ordinal) { ["r"] = null, ["g"] = null, ["b"] = null });

    public static ValueTask<IReadOnlyDictionary<string, object?>> Color(object? map)
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["color"] = map });
}

/// <summary>Splits a UInt8 RGB map into its R, G, B byte channels.</summary>
public sealed class Rgb24SplitNode : Node
{
    internal Rgb24SplitNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<Vector3D<byte>>("color", out var color))
            return ColorNodeOutputs.NullChannels(false); // no data -> null channels

        return ColorNodeOutputs.Channels(
            color.GetChannel(0),
            color.GetChannel(1),
            color.GetChannel(2));
    }
}

/// <summary>The "color.split.rgb24" node type: UInt8 RGB map -> R/G/B byte channels.</summary>
[NodeExport]
public sealed class Rgb24SplitNodeType : NodeType
{
    public Rgb24SplitNodeType() : base("color.split.rgb24") { }

    public override string Name => $"Split {TypeDisplay.Name(typeof(Vector3D<byte>))}";
    public override string? Description => $"Splits a {TypeDisplay.Name(typeof(Vector3D<byte>))} map into its R, G and B byte channels.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("color", typeof(Vector3D<byte>), "The RGB map to split."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("r", typeof(byte[,]), "Red channel."),
        new PortSpec("g", typeof(byte[,]), "Green channel."),
        new PortSpec("b", typeof(byte[,]), "Blue channel."),
    };

    public override Node Create() => new Rgb24SplitNode(this);
}

/// <summary>Splits a UInt8 RGBA map into its R, G, B and A byte channels.</summary>
public sealed class Rgba32SplitNode : Node
{
    internal Rgba32SplitNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<Vector4D<byte>>("color", out var color))
            return ColorNodeOutputs.NullChannels(true); // no data -> null channels

        return ColorNodeOutputs.Channels(
            color.GetChannel(0),
            color.GetChannel(1),
            color.GetChannel(2),
            color.GetChannel(3));
    }
}

/// <summary>The "color.split.rgba32" node type: UInt8 RGBA map -> R/G/B/A byte channels.</summary>
[NodeExport]
public sealed class Rgba32SplitNodeType : NodeType
{
    public Rgba32SplitNodeType() : base("color.split.rgba32") { }

    public override string Name => $"Split {TypeDisplay.Name(typeof(Vector4D<byte>))}";
    public override string? Description => $"Splits a {TypeDisplay.Name(typeof(Vector4D<byte>))} map into its R, G, B and A byte channels.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("color", typeof(Vector4D<byte>), "The RGBA map to split."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("r", typeof(byte[,]), "Red channel."),
        new PortSpec("g", typeof(byte[,]), "Green channel."),
        new PortSpec("b", typeof(byte[,]), "Blue channel."),
        new PortSpec("a", typeof(byte[,]), "Alpha channel."),
    };

    public override Node Create() => new Rgba32SplitNode(this);
}

/// <summary>Splits a Vector3D<float> map into its R, G, B float channels.</summary>
public sealed class RgbF32SplitNode : Node
{
    internal RgbF32SplitNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<Vector3D<float>>("color", out var color))
            return ColorNodeOutputs.NullChannels(false); // no data -> null channels

        return ColorNodeOutputs.Channels(
            color.GetChannel(0),
            color.GetChannel(1),
            color.GetChannel(2));
    }
}

/// <summary>The "color.split.rgbf32" node type: Vector3D<float> map -> R/G/B float channels.</summary>
[NodeExport]
public sealed class RgbF32SplitNodeType : NodeType
{
    public RgbF32SplitNodeType() : base("color.split.rgbf32") { }

    public override string Name => $"Split {TypeDisplay.Name(typeof(Vector3D<float>))}";
    public override string? Description => $"Splits a {TypeDisplay.Name(typeof(Vector3D<float>))} map into its R, G and B float channels.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("color", typeof(Vector3D<float>), "The Vector3D<float> map to split."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("r", typeof(float[,]), "Red channel."),
        new PortSpec("g", typeof(float[,]), "Green channel."),
        new PortSpec("b", typeof(float[,]), "Blue channel."),
    };

    public override Node Create() => new RgbF32SplitNode(this);
}

/// <summary>Splits a Float32 RGBA map into its R, G, B and A float channels.</summary>
public sealed class RgbaF32SplitNode : Node
{
    internal RgbaF32SplitNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<Vector4D<float>>("color", out var color))
            return ColorNodeOutputs.NullChannels(true); // no data -> null channels

        return ColorNodeOutputs.Channels(
            color.GetChannel(0),
            color.GetChannel(1),
            color.GetChannel(2),
            color.GetChannel(3));
    }
}

/// <summary>The "color.split.rgbaf32" node type: Float32 RGBA map -> R/G/B/A float channels.</summary>
[NodeExport]
public sealed class RgbaF32SplitNodeType : NodeType
{
    public RgbaF32SplitNodeType() : base("color.split.rgbaf32") { }

    public override string Name => $"Split {TypeDisplay.Name(typeof(Vector4D<float>))}";
    public override string? Description => $"Splits a {TypeDisplay.Name(typeof(Vector4D<float>))} map into its R, G, B and A float channels.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("color", typeof(Vector4D<float>), "The RGBA float map to split."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("r", typeof(float[,]), "Red channel."),
        new PortSpec("g", typeof(float[,]), "Green channel."),
        new PortSpec("b", typeof(float[,]), "Blue channel."),
        new PortSpec("a", typeof(float[,]), "Alpha channel."),
    };

    public override Node Create() => new RgbaF32SplitNode(this);
}

/// <summary>Composes R, G, B byte channels into a UInt8 RGB map (all channels must be the same size).</summary>
public sealed class Rgb24ComposeNode : Node
{
    internal Rgb24ComposeNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<byte[,]>("r", out var r) || !ctx.TryGetInput<byte[,]>("g", out var g) || !ctx.TryGetInput<byte[,]>("b", out var b))
            return ColorNodeOutputs.Color(null); // no data -> null

        if (r.GetLength(0) != g.GetLength(0) || r.GetLength(1) != g.GetLength(1) ||
            r.GetLength(0) != b.GetLength(0) || r.GetLength(1) != b.GetLength(1))
            throw new NodeConfigurationException(this, "'r', 'g' and 'b' must be the same size.");

        int h = r.GetLength(0), w = r.GetLength(1);
        return ColorNodeOutputs.Color(new Vector3D<byte>(w, h, ColorMapChannels.Combine8(w, h, 3, new System.Array[] { r, g, b })));
    }
}

/// <summary>The "color.compose.rgb24" node type: R/G/B byte channels -> UInt8 RGB map.</summary>
[NodeExport]
public sealed class Rgb24ComposeNodeType : NodeType
{
    public Rgb24ComposeNodeType() : base("color.compose.rgb24") { }

    public override string Name => $"Compose {TypeDisplay.Name(typeof(Vector3D<byte>))}";
    public override string? Description => $"Composes R, G and B byte channels (same size) into a {TypeDisplay.Name(typeof(Vector3D<byte>))} map.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("r", typeof(byte[,]), "Red channel."),
        new PortSpec("g", typeof(byte[,]), "Green channel."),
        new PortSpec("b", typeof(byte[,]), "Blue channel."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("color", typeof(Vector3D<byte>), "The composed RGB map."),
    };

    public override Node Create() => new Rgb24ComposeNode(this);
}

/// <summary>Composes R, G, B, A byte channels into a UInt8 RGBA map (all channels must be the same size).</summary>
public sealed class Rgba32ComposeNode : Node
{
    internal Rgba32ComposeNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<byte[,]>("r", out var r) || !ctx.TryGetInput<byte[,]>("g", out var g) ||
            !ctx.TryGetInput<byte[,]>("b", out var b) || !ctx.TryGetInput<byte[,]>("a", out var a))
            return ColorNodeOutputs.Color(null); // no data -> null

        if (r.GetLength(0) != g.GetLength(0) || r.GetLength(1) != g.GetLength(1) ||
            r.GetLength(0) != b.GetLength(0) || r.GetLength(1) != b.GetLength(1) ||
            r.GetLength(0) != a.GetLength(0) || r.GetLength(1) != a.GetLength(1))
            throw new NodeConfigurationException(this, "'r', 'g', 'b' and 'a' must be the same size.");

        int h = r.GetLength(0), w = r.GetLength(1);
        return ColorNodeOutputs.Color(new Vector4D<byte>(w, h, ColorMapChannels.Combine8(w, h, 4, new System.Array[] { r, g, b, a })));
    }
}

/// <summary>The "color.compose.rgba32" node type: R/G/B/A byte channels -> UInt8 RGBA map.</summary>
[NodeExport]
public sealed class Rgba32ComposeNodeType : NodeType
{
    public Rgba32ComposeNodeType() : base("color.compose.rgba32") { }

    public override string Name => $"Compose {TypeDisplay.Name(typeof(Vector4D<byte>))}";
    public override string? Description => $"Composes R, G, B and A byte channels (same size) into a {TypeDisplay.Name(typeof(Vector4D<byte>))} map.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("r", typeof(byte[,]), "Red channel."),
        new PortSpec("g", typeof(byte[,]), "Green channel."),
        new PortSpec("b", typeof(byte[,]), "Blue channel."),
        new PortSpec("a", typeof(byte[,]), "Alpha channel."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("color", typeof(Vector4D<byte>), "The composed RGBA map."),
    };

    public override Node Create() => new Rgba32ComposeNode(this);
}

/// <summary>Composes R, G, B float channels into a Vector3D<float> map (all channels must be the same size).</summary>
public sealed class RgbF32ComposeNode : Node
{
    internal RgbF32ComposeNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<float[,]>("r", out var r) || !ctx.TryGetInput<float[,]>("g", out var g) || !ctx.TryGetInput<float[,]>("b", out var b))
            return ColorNodeOutputs.Color(null); // no data -> null

        if (r.GetLength(0) != g.GetLength(0) || r.GetLength(1) != g.GetLength(1) ||
            r.GetLength(0) != b.GetLength(0) || r.GetLength(1) != b.GetLength(1))
            throw new NodeConfigurationException(this, "'r', 'g' and 'b' must be the same size.");

        int h = r.GetLength(0), w = r.GetLength(1);
        return ColorNodeOutputs.Color(new Vector3D<float>(w, h, ColorMapChannels.Combine32(w, h, 3, new System.Array[] { r, g, b })));
    }
}

/// <summary>The "color.compose.rgbf32" node type: R/G/B float channels -> Vector3D<float> map.</summary>
[NodeExport]
public sealed class RgbF32ComposeNodeType : NodeType
{
    public RgbF32ComposeNodeType() : base("color.compose.rgbf32") { }

    public override string Name => $"Compose {TypeDisplay.Name(typeof(Vector3D<float>))}";
    public override string? Description => $"Composes R, G and B float channels (same size) into a {TypeDisplay.Name(typeof(Vector3D<float>))} map.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("r", typeof(float[,]), "Red channel."),
        new PortSpec("g", typeof(float[,]), "Green channel."),
        new PortSpec("b", typeof(float[,]), "Blue channel."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("color", typeof(Vector3D<float>), "The composed Vector3D<float> map."),
    };

    public override Node Create() => new RgbF32ComposeNode(this);
}

/// <summary>Composes R, G, B, A float channels into a Float32 RGBA map (all channels must be the same size).</summary>
public sealed class RgbaF32ComposeNode : Node
{
    internal RgbaF32ComposeNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<float[,]>("r", out var r) || !ctx.TryGetInput<float[,]>("g", out var g) ||
            !ctx.TryGetInput<float[,]>("b", out var b) || !ctx.TryGetInput<float[,]>("a", out var a))
            return ColorNodeOutputs.Color(null); // no data -> null

        if (r.GetLength(0) != g.GetLength(0) || r.GetLength(1) != g.GetLength(1) ||
            r.GetLength(0) != b.GetLength(0) || r.GetLength(1) != b.GetLength(1) ||
            r.GetLength(0) != a.GetLength(0) || r.GetLength(1) != a.GetLength(1))
            throw new NodeConfigurationException(this, "'r', 'g', 'b' and 'a' must be the same size.");

        int h = r.GetLength(0), w = r.GetLength(1);
        return ColorNodeOutputs.Color(new Vector4D<float>(w, h, ColorMapChannels.Combine32(w, h, 4, new System.Array[] { r, g, b, a })));
    }
}

/// <summary>The "color.compose.rgbaf32" node type: R/G/B/A float channels -> Float32 RGBA map.</summary>
[NodeExport]
public sealed class RgbaF32ComposeNodeType : NodeType
{
    public RgbaF32ComposeNodeType() : base("color.compose.rgbaf32") { }

    public override string Name => $"Compose {TypeDisplay.Name(typeof(Vector4D<float>))}";
    public override string? Description => $"Composes R, G, B and A float channels (same size) into a {TypeDisplay.Name(typeof(Vector4D<float>))} map.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("r", typeof(float[,]), "Red channel."),
        new PortSpec("g", typeof(float[,]), "Green channel."),
        new PortSpec("b", typeof(float[,]), "Blue channel."),
        new PortSpec("a", typeof(float[,]), "Alpha channel."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("color", typeof(Vector4D<float>), "The composed RGBA float map."),
    };

    public override Node Create() => new RgbaF32ComposeNode(this);
}

