using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Generates a 2D fractal Perlin-noise height field as a source node: a seeded, reproducible
/// <c>Float32[,]</c> (an <see cref="IPlugField2D{float}"/> — the engine's native height-field
/// representation of a <c>float[,]</c>). Every parameter (width, height, scale, octaves,
/// persistence, lacunarity, seed) is a settable input with a sensible default, so the node works
/// as a standalone source with no wires — exactly the foothold the editor needs to render
/// something without any editing interaction yet.
/// </summary>
[NodeExport]
public sealed class PerlinNodeType : NodeType
{
    public const string DefaultId = "noise.perlin2d";

    public PerlinNodeType() : this(DefaultId) { }

    public PerlinNodeType(string id) : base(id) { }

    public override string Name => "Perlin Noise 2D";
    public override string Group => "Sources";
    public override string? Description =>
        "Generates a seeded fractal Perlin-noise height field (Float32[,]). A reproducible source of terrain-like data.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("width", typeof(int), 256, new NumberEditor(), "Field width in cells."),
        new PortSpec("height", typeof(int), 256, new NumberEditor(), "Field height in cells."),
        new PortSpec("scale", typeof(float), 64f, new NumberEditor(), "Size (in cells) of one noise period; larger means broader features."),
        new PortSpec("octaves", typeof(int), 5, new NumberEditor(), "Number of fractal octaves (detail)."),
        new PortSpec("persistence", typeof(float), 0.5f, new NumberEditor(), "Per-octave amplitude falloff."),
        new PortSpec("lacunarity", typeof(float), 2f, new NumberEditor(), "Per-octave frequency multiplier."),
        new PortSpec("seed", typeof(int), 0, new NumberEditor(), "Seed; the same seed always yields the same field."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("field", typeof(IPlugField2D<float>), "The generated height field (a Float32[,])."),
    };

    public override Node Create() => new PerlinNode(this);
}

/// <summary>The runtime node behind <see cref="PerlinNodeType"/>: pulls its parameters and emits the field.</summary>
public sealed class PerlinNode : Node
{
    internal PerlinNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();

        // Every parameter is a settable input with a default; GetInput resolves the inline value
        // when nothing is connected or pinned, so the node works as a standalone source.
        int width = ctx.GetInput<int>("width");
        int height = ctx.GetInput<int>("height");
        float scale = ctx.GetInput<float>("scale");
        int octaves = ctx.GetInput<int>("octaves");
        float persistence = ctx.GetInput<float>("persistence");
        float lacunarity = ctx.GetInput<float>("lacunarity");
        int seed = ctx.GetInput<int>("seed");

        if (width <= 0 || height <= 0)
        {
            MarkNulled($"width/height must be positive (got {width}×{height}).");
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["field"] = null });
        }

        var generator = new PerlinNoise2D(seed);
        var field = generator.Generate(width, height, scale, octaves, persistence, lacunarity);

        // Wrap the native float[,] into the engine's height-field representation so it flows through
        // the layer bridge as a HeightMap (and displays as Float32[,]).
        var wrapped = (IPlugField2D<float>)PlugField.Wrap(field);
        MarkSuccess($"{width}×{height}, {octaves} octave(s), seed {seed}.");
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["field"] = wrapped });
    }
}