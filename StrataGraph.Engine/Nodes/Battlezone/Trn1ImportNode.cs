using Bz1TrnFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;

namespace StrataGraph.Engine.Nodes.Battlezone;

/// <summary>
/// Reads a Battlezone <c>.TRN</c> mission/terrain configuration file and exposes the zone-layout section
/// that determines the terrain's spatial extent: the <c>[Layer0]</c>..<c>[Layer7]</c> procedural material
/// layers and the <c>[Size]</c> map bounds (MinX/MinZ/Width/Depth). Outputs use path-style
/// <c>Section/Key</c> names (e.g. <c>Layer0/ElevationStart</c>, <c>Size/Width</c>) so a workflow can bind
/// them directly. The TRN stores the terrain's elevation/slope band and material per layer — not the zone
/// grid itself — so these feed the workflow's conditionals that decide whether a <c>battlezone.zone.{hgt,mat,lgt}.heuristic</c>
/// is needed to recover the zone grid of a header-less zone file.
/// </summary>
public sealed class Trn1ImportNode : Node
{
    /// <summary>The layer sections the TRN format defines (<c>[Layer0]</c>..<c>[Layer7]</c>).</summary>
    internal const int LayerCount = Trn1File.LAYER_COUNT;

    internal Trn1ImportNode(NodeType type) : base(type) { }

    public override object? GetContentFingerprint()
    {
        var path = GetValue<string>("path");
        if (!string.IsNullOrWhiteSpace(path))
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : "missing-file";
        }
        return GetValue<Types.StreamValue>("stream") is not null ? "stream" : "empty";
    }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        // Resolve the source: a file path wins when present, otherwise a stream, otherwise there is no input.
        var path = ctx.TryGetInput<string>("path", out var p) ? p : null;
        byte[]? data = null;
        Stream? stream = null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (!File.Exists(path))
                throw new NodeConfigurationException(this, $"{Type.Name}: TRN file not found: {path}");
            data = File.ReadAllBytes(path);
        }
        else if (ctx.TryGetInput<Types.StreamValue>("stream", out var streamValue) && streamValue is { } sv && sv.HasContent)
        {
            stream = sv.Stream;
        }
        else
        {
            throw new NodeConfigurationException(this, $"{Type.Name}: no TRN input — neither a 'path' nor a 'stream' was provided.");
        }

        var task = Task.Run(() =>
        {
            if (stream != null)
            {
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                data = buffer.ToArray();
            }
            cancellation.ThrowIfCancellationRequested();
            var trn = Trn1File.Read(data!);
            return (IReadOnlyDictionary<string, object?>)BuildOutputs(trn);
        }, cancellation);

        return new ValueTask<IReadOnlyDictionary<string, object?>>(task);
    }

    /// <summary>
    /// Builds the node's outputs from a parsed TRN: every key of every <c>[Layer0]</c>..<c>[Layer7]</c>
    /// section, plus the <c>[Size]</c> map-bounds keys, named <c>Section/Key</c> (e.g.
    /// <c>Layer0/ElevationStart</c>, <c>Size/Width</c>).
    /// </summary>
    public static IReadOnlyDictionary<string, object?> BuildOutputs(Trn1File trn)
    {
        if (trn is null) throw new ArgumentNullException(nameof(trn));
        var outputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        for (int layer = 0; layer < LayerCount; layer++)
        {
            var section = $"Layer{layer}";
            var definition = trn.GetLayer(layer);
            outputs[$"{section}/ElevationStart"] = definition.ElevationStart;
            outputs[$"{section}/ElevationEnd"] = definition.ElevationEnd;
            outputs[$"{section}/SlopeStart"] = definition.SlopeStart;
            outputs[$"{section}/SlopeEnd"] = definition.SlopeEnd;
            outputs[$"{section}/Material"] = definition.Material;
        }

        // The [Size] section holds the map's spatial bounds; expose them with path-style names. The game
        // reads Width/Depth/MinX/MinZ here (and Height for the height map) — see MakeTRN.c / zonemgr.c.
        outputs["Size/MinX"] = trn.GetInt("Size", "MinX", 0);
        outputs["Size/MinZ"] = trn.GetInt("Size", "MinZ", 0);
        outputs["Size/Width"] = trn.GetInt("Size", "Width", 0);
        outputs["Size/Depth"] = trn.GetInt("Size", "Depth", 0);
        outputs["Size/Height"] = trn.GetFloat("Size", "Height", 0f);

        return outputs;
    }
}

/// <summary>The "battlezone.trn1.import" node type: reads a Battlezone <c>.TRN</c> configuration file.</summary>
[NodeExport]
public sealed class Trn1ImportNodeType : NodeType
{
    public Trn1ImportNodeType() : base("battlezone.trn1.import") { }

    public override string Name => "BZ1/BZ98R TRN Import";
    public override string? Description => "Reads a Battlezone .TRN mission/terrain configuration file and exposes the zone-layout sections ([Layer0]..[Layer7] and the [Size] map bounds) as path-style Section/Key outputs.";
    public override string Group => "Battlezone";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), null, new FilePathEditor { IsSave = false, Filter = "TRN files (*.trn)|*.trn|All files (*.*)|*.*" }, "Path to the .TRN file."),
        PortSpec.Any("stream", "An alternative to 'path': a stream of TRN-file bytes (e.g. from a Standard In source)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = BuildOutputSpecs();

    private static IReadOnlyList<PortSpec> BuildOutputSpecs()
    {
        var specs = new List<PortSpec>();
        for (int layer = 0; layer < Trn1ImportNode.LayerCount; layer++)
        {
            specs.Add(new PortSpec($"Layer{layer}/ElevationStart", typeof(int), $"Layer {layer} minimum elevation (decimeters)."));
            specs.Add(new PortSpec($"Layer{layer}/ElevationEnd", typeof(int), $"Layer {layer} maximum elevation (decimeters)."));
            specs.Add(new PortSpec($"Layer{layer}/SlopeStart", typeof(int), $"Layer {layer} minimum slope (degrees)."));
            specs.Add(new PortSpec($"Layer{layer}/SlopeEnd", typeof(int), $"Layer {layer} maximum slope (degrees)."));
            specs.Add(new PortSpec($"Layer{layer}/Material", typeof(int), $"Layer {layer} terrain material index (8 disables)."));
        }
        specs.Add(new PortSpec("Size/MinX", typeof(int), "Map bounds: minimum X (west) in the [Size] section."));
        specs.Add(new PortSpec("Size/MinZ", typeof(int), "Map bounds: minimum Z (north) in the [Size] section."));
        specs.Add(new PortSpec("Size/Width", typeof(int), "Map bounds: width (east-west extent) in the [Size] section."));
        specs.Add(new PortSpec("Size/Depth", typeof(int), "Map bounds: depth (north-south extent) in the [Size] section."));
        specs.Add(new PortSpec("Size/Height", typeof(float), "Map bounds: height-map height in the [Size] section."));
        return specs;
    }

    public override Node Create() => new Trn1ImportNode(this);
}