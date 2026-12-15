using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;
using Bz2TerFile;

namespace StrataGraph.Engine.Nodes.Battlezone;

/// <summary>Shared output plumbing for the normal nodes: one Float32 RGB field (R=X, G=Y, B=Z) or null.</summary>
internal static class NormalOutputs
{
    public static ValueTask<IReadOnlyDictionary<string, object?>> Of(int w, int h, Vector3D<float>[,] normals)
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["normal"] = new PlugAdapter2D<Vector3D<float>>(normals) });

    public static ValueTask<IReadOnlyDictionary<string, object?>> Null()
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["normal"] = null });
}

/// <summary>
/// Decodes a stored byte normal map (one byte per vertex, an index into the 256-entry BZ2
/// pitch/yaw table) into a Float32 RGB map (R=X, G=Y, B=Z; Y up) â€” the inverse of the byte
/// packing a BZ2 TER file uses.
/// </summary>
public sealed class NormalDecodeNode : Node
{
    internal NormalDecodeNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<object>("stored", out var stored) || stored is null)
            return NormalOutputs.Null(); // no data -> null output, never abort the run

        // A rank-agnostic per-entry lookup (each stored byte → its normal), preserving the input's rank and kind
        // (a byte → a Vector3D<float>, a byte[,] → a Vector3D<float>[,], a byte field → a field of normals, …).
        var normals = Types.PlugField.MaterializeLike(stored, typeof(Vector3D<float>), v =>
        {
            var n = TerrainMath.DecodeStoredNormal((byte)v!);
            return new Vector3D<float>(n.X, n.Y, n.Z);
        });
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["normal"] = normals });
    }
}

/// <summary>The "battlezone.ter.normal.decode" node type: stored byte normals -> a Float32 RGB normal map.</summary>
[NodeExport]
public sealed class NormalDecodeNodeType : NodeType
{
    public NormalDecodeNodeType() : base("battlezone.ter.normal.decode") { }

    public override string Name => "BZ2/BZCC Normal Decode";
    public override string? Description =>
        "Decodes stored byte normals (one byte per vertex, an index into the 256-entry pitch/yaw table) into a Float32 RGB normal map (R=X, G=Y, B=Z; Y up).";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("stored", typeof(byte), "The stored byte normals (a byte, a byte array, or a byte field — any rank; e.g. a TER Import 'normal' output)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("normal", typeof(Vector3D<float>), "Vertex normals as a Float32 RGB (R=X, G=Y, B=Z), at the same rank as the input."),
    };

    public override Node Create() => new NormalDecodeNode(this);
}

/// <summary>
/// Encodes a Float32 RGB normal map (R=X, G=Y, B=Z; Y up) into a stored byte normal map: each
/// vertex takes the closest entry of the 256-entry BZ2 pitch/yaw table (the game's quantization).
/// </summary>
public sealed class NormalEncodeNode : Node
{
    internal NormalEncodeNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<object>("normal", out var normal) || normal is null)
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["stored"] = null }); // no data -> null

        // A rank-agnostic per-entry lookup (each normal → its closest stored byte), preserving the input's rank and kind
        // (a Vector3D<float> → a byte, a Vector3D<float>[,] → a byte[,], a normal field → a byte field, …).
        var stored = Types.PlugField.MaterializeLike(normal, typeof(byte), v =>
        {
            var n = (Vector3D<float>)v!;
            return (byte)TerrainMath.EncodeStoredNormal(n.X, n.Y, n.Z);
        });
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["stored"] = stored });
    }
}

/// <summary>The "battlezone.ter.normal.encode" node type: a Float32 RGB normal map -> stored byte normals.</summary>
[NodeExport]
public sealed class NormalEncodeNodeType : NodeType
{
    public NormalEncodeNodeType() : base("battlezone.ter.normal.encode") { }

    public override string Name => "BZ2/BZCC Normal Encode";
    public override string? Description =>
        "Encodes a Float32 RGB normal map (R=X, G=Y, B=Z; Y up) into stored byte normals (the closest entry of the 256-entry pitch/yaw table).";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("normal", typeof(Vector3D<float>), "Vertex normals as a Float32 RGB (R=X, G=Y, B=Z), at any rank."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("stored", typeof(byte), "The stored byte normals (one byte per vertex), at the same rank as the input."),
    };

    public override Node Create() => new NormalEncodeNode(this);
}

/// <summary>
/// Computes a vertex normal per grid point from a float height map using the game's exact
/// six-neighbor triangle-normal average (<see cref="TerrainMath.GenerateNormal"/>).
/// </summary>
public sealed class NormalGenerateNode : Node
{
    internal NormalGenerateNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<float[,]>("height", out var height))
            return NormalOutputs.Null(); // no data -> null outputs, never abort the run

        float gridsPerMeter = ctx.GetInput<float>("gridsPerMeter");
        if (gridsPerMeter <= 0f)
            throw new NodeConfigurationException(this, $"'gridsPerMeter' must be positive (got {gridsPerMeter}).");

        int h = height.GetLength(0), w = height.GetLength(1);
        float HeightAt(int x, int z) => height[z, x];

        var rgb = new Vector3D<float>[h, w];
        for (int z = 0; z < h; z++)
            for (int x = 0; x < w; x++)
            {
                if ((x & 15) == 0)
                    cancellation.ThrowIfCancellationRequested();
                var n = TerrainMath.GenerateNormal(HeightAt, w, h, x, z, gridsPerMeter);
                rgb[z, x] = new Vector3D<float>(n.X, n.Y, n.Z);
            }
        return NormalOutputs.Of(w, h, rgb);
    }
}

/// <summary>The "battlezone.ter.normal.generate" node type: float height map -> a Float32 RGB normal map.</summary>
[NodeExport]
public sealed class NormalGenerateNodeType : NodeType
{
    public NormalGenerateNodeType() : base("battlezone.ter.normal.generate") { }

    public override string Name => "BZ2/BZCC Normal Generate";
    public override string? Description =>
        "Computes vertex normals from a float height map using the game's six-neighbor triangle-normal average, as a Float32 RGB map (R=X, G=Y, B=Z).";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("height", typeof(float[,]), "The vertex height map (e.g. a TER Import 'height32' output, or a BZCC Upsample output)."),
        new PortSpec("gridsPerMeter", typeof(float), 0.5f, new NumberEditor(), "Grid units per meter (0.5 for the 16-wide grid the game uses)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("normal", typeof(IPlugField2D<Vector3D<float>>), "Vertex normals as a Float32 RGB map (R=X, G=Y, B=Z)."),
    };

    public override Node Create() => new NormalGenerateNode(this);
}