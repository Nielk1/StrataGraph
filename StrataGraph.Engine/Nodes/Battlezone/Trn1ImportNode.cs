using System.Globalization;
using Bz1TrnFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;

namespace StrataGraph.Engine.Nodes.Battlezone;

/// <summary>
/// Reads a Battlezone <c>.TRN</c> mission/terrain configuration file and exposes the zone-layout section
/// that determines the terrain's spatial extent: the <c>[Layer0]</c>..<c>[Layer7]</c> procedural material
/// layers and the <c>[Size]</c> map bounds (MinX/MinZ/Width/Depth). Outputs use path-style
/// <c>Section/Key</c> names (e.g. <c>Layer0/ElevationStart</c>, <c>Size/Width</c>) so a workflow can bind
/// them directly. Width and Depth are BZ1 world extents in meters.
/// </summary>
public sealed class Trn1ImportNode : ZoneImportNodeBase
{
    /// <summary>The layer sections the TRN format defines (<c>[Layer0]</c>..<c>[Layer7]</c>).</summary>
    internal const int LayerCount = Trn1File.LAYER_COUNT;

    internal Trn1ImportNode(NodeType type) : base(type, "trn") { }

    protected override IReadOnlyDictionary<string, object?> Read(Stream input, EvaluationContext ctx)
        => BuildOutputs(Trn1File.Read(input));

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

        // The pinned Trn1File.GetInt skips the leading sign. Parse the bounds as whole
        // meters here so a negative origin survives and a fractional zone cannot be truncated.
        foreach (string key in new[] { "MinX", "MinZ", "Width", "Depth" })
        {
            var raw = trn.GetString("Size", key)?.Split(';', '#')[0].Trim();
            int meters = 0;
            if (!string.IsNullOrEmpty(raw) && !int.TryParse(raw, NumberStyles.Integer | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out meters))
                throw new InvalidDataException($"TRN [Size] {key} must be a whole number of meters, got '{raw}'.");
            outputs[$"Size/{key}"] = meters;
        }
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
        ZoneImportNodeBase.MapInput(),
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