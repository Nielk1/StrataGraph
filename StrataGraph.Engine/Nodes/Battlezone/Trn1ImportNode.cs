using System.Globalization;
using Bz1TrnFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes.Battlezone;

/// <summary>
/// Reads a Battlezone <c>.TRN</c> mission/terrain configuration file and exposes the zone-layout section
/// that determines the terrain's spatial extent: the <c>[Layer0]</c>..<c>[Layer7]</c> procedural material
/// layers and the <c>[Size]</c> map bounds (MinX/MinZ/Width/Depth). Outputs use path-style
/// <c>Section/Key</c> names (e.g. <c>Layer0/ElevationStart</c>, <c>Size/Width</c>) so a workflow can bind
/// them directly. Width and Depth are BZ1 world extents in meters.
/// </summary>
public sealed class Trn1ImportNode : Node
{
    /// <summary>The layer sections the TRN format defines (<c>[Layer0]</c>..<c>[Layer7]</c>).</summary>
    internal const int LayerCount = Trn1File.LAYER_COUNT;

    internal Trn1ImportNode(NodeType type) : base(type) { }

    /// <summary>
    /// Resolves the TRN source: an explicit <c>path</c> wins; otherwise a <c>map</c> file's same-stem
    /// <c>.trn</c> companion is located (extension case is matched case-insensitively, since game
    /// archives mix case even on case-sensitive systems); otherwise a <c>stream</c> is read.
    /// </summary>
    public override object? GetContentFingerprint()
    {
        var path = ResolvePath(GetValue<string>("path"), GetValue<string>("map"));
        if (path == null) return GetValue<StreamValue>("stream") is null ? "empty" : "stream";
        var file = new FileInfo(path);
        return file.Exists ? (path, file.LastWriteTimeUtc.Ticks, file.Length) : "missing-file";
    }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
        => new(Task.Run(() => ReadSource(ctx, cancellation), cancellation));

    private static string? ResolvePath(string? path, string? map)
    {
        if (!string.IsNullOrWhiteSpace(path)) return path;
        if (string.IsNullOrWhiteSpace(map)) return null;
        var candidate = Path.GetFullPath(Path.ChangeExtension(map, "trn"));
        if (File.Exists(candidate)) return candidate;
        var directory = Path.GetDirectoryName(candidate)!;
        if (!Directory.Exists(directory)) return null;
        var name = Path.GetFileName(candidate);
        return Directory.EnumerateFiles(directory)
            .Where(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal).FirstOrDefault();
    }

    private IReadOnlyDictionary<string, object?> ReadSource(EvaluationContext ctx, CancellationToken cancellation)
    {
        ctx.TryGetInput<string>("path", out var path);
        // StreamValue.HasContent consumes a byte. Read from the current position and leave the stream open.
        if (string.IsNullOrWhiteSpace(path) && ctx.TryGetInput<StreamValue>("stream", out var source) && source != null)
        {
            if (source.Stream.CanSeek) return BuildOutputs(Trn1File.Read(source.Stream));
            using var buffer = new MemoryStream();
            source.Stream.CopyTo(buffer);
            cancellation.ThrowIfCancellationRequested();
            buffer.Position = 0;
            return BuildOutputs(Trn1File.Read(buffer));
        }

        ctx.TryGetInput<string>("map", out var map);
        path = ResolvePath(path, map);
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (!File.Exists(path))
                throw new NodeConfigurationException(this, $"{Type.Name}: file not found: {path}");
            using var input = File.OpenRead(path);
            return BuildOutputs(Trn1File.Read(input));
        }

        // No source at all: a soft fail. Pass null on for every output so conditional flows can
        // detect the empty input (the node shows blue rather than red).
        MarkNulled("No input supplied: neither a 'path' nor a 'stream' was provided.");
        return EmptyOutputs();
    }

    /// <summary>
    /// All-null outputs for the soft-fail passthrough: every output port is null so conditional
    /// flows can detect the empty input (the node shows blue rather than red).
    /// </summary>
    private static IReadOnlyDictionary<string, object?> EmptyOutputs()
    {
        var outputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in Trn1ImportNodeType.OutputSpecs) outputs[spec.Name] = null;
        return outputs;
    }

    private static IReadOnlyDictionary<string, object?> BuildOutputs(Trn1File trn)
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
        new PortSpec("map", typeof(string), null, new FilePathEditor(), "Optional map file. Look for a same-stem .trn companion when no explicit path or stream is supplied."),
        PortSpec.Any("stream", "An alternative to 'path': a stream of TRN-file bytes (e.g. from a Standard In source)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = OutputSpecs;

    internal static IReadOnlyList<PortSpec> OutputSpecs = BuildOutputSpecs();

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