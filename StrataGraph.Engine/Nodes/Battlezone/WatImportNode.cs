using Bz2WatFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes.Battlezone;

/// <summary>
/// Reads a Battlezone II / BZCC water definition file (<c>.WAT</c>) and exposes its data as typed outputs.
/// The file's last-write time/length participate in the cache stamp, so an edited file is picked up.
/// </summary>
public sealed class WatImportNode : Node
{
    internal WatImportNode(NodeType type) : base(type) { }

    /// <summary>
    /// All-null outputs for the soft-fail passthrough: every output port is null so conditional
    /// flows can detect the empty input (the node shows blue rather than red).
    /// </summary>
    private static IReadOnlyDictionary<string, object?> EmptyOutputs()
    {
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var spec in WatImportNodeType.OutputSpecs) outputs[spec.Name] = null;
        return outputs;
    }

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
        var path = ctx.TryGetInput<string>("path", out var p) ? p : null;
        byte[]? data = null;
        Stream? stream = null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (!File.Exists(path))
                throw new NodeConfigurationException(this, $"WAT file not found: {path}");
            data = File.ReadAllBytes(path);
        }
        else if (ctx.TryGetInput<Types.StreamValue>("stream", out var streamValue) && streamValue is { } sv && sv.HasContent)
        {
            stream = sv.Stream;
        }
        else
        {
            // No source at all: a soft fail. Pass null on for every output so conditional flows can
            // detect the empty input (the node shows blue rather than red).
            MarkNulled("No input supplied: neither a 'path' nor a 'stream' was provided.");
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(EmptyOutputs());
        }

        var task = Task.Run(() =>
        {
            if (stream != null)
            {
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                data = buffer.ToArray();
            }
            var wat = WatFile.Read(data!);
            cancellation.ThrowIfCancellationRequested();
            var outputs = new Dictionary<string, object?>(BuildOutputs(wat))
            {
                ["template"] = new RawContent(data!, "wat"),
                ["version"] = wat.Version,
                ["width"] = wat.Width,
                ["height"] = wat.Height,
            };
            return (IReadOnlyDictionary<string, object?>)outputs;
        }, cancellation);

        return new ValueTask<IReadOnlyDictionary<string, object?>>(task);
    }

    public static IReadOnlyDictionary<string, object?> BuildOutputs(WatFile wat)
    {
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["gridMinX"] = (int)wat.GridMinX,
            ["gridMinZ"] = (int)wat.GridMinZ,
            ["gridMaxX"] = (int)wat.GridMaxX,
            ["gridMaxZ"] = (int)wat.GridMaxZ,
        };

        for (int i = 0; i < WatFile.MaxWaterLayers; i++)
        {
            var layer = wat.Layers[i];
            outputs[$"layerHeight{i}"] = layer.LayerHeight;
            outputs[$"layerDamage{i}"] = layer.LayerDamage;
            outputs[$"waterTexture{i}"] = System.Text.Encoding.UTF8.GetString(layer.WaterTexture);
            outputs[$"bumpTexture{i}"] = System.Text.Encoding.UTF8.GetString(layer.BumpTexture);
            outputs[$"waterVel{i}"] = layer.WaterVel;
            outputs[$"bumpVel{i}"] = layer.BumpVel;
            outputs[$"waterDir{i}"] = layer.WaterDir;
            outputs[$"waterRepeat{i}"] = layer.WaterRepeat;
            outputs[$"bumpDir{i}"] = layer.BumpDir;
            outputs[$"bumpRepeat{i}"] = layer.BumpRepeat;
            outputs[$"doReflect{i}"] = layer.DoReflect;
        }

        var grid = wat.WaterIndex;
        outputs["waterIndex"] = grid is not null ? new PlugAdapter2D<byte>(grid) : null;
        return outputs;
    }
}

/// <summary>The "battlezone.wat.import" node type.</summary>
[NodeExport]
public sealed class WatImportNodeType : NodeType
{
    public WatImportNodeType() : base("battlezone.wat.import") { }

    public override string Name => "BZ2/BZCC WAT Import";
    public override string? Description => "Reads a Battlezone II / BZCC water definition (.WAT) file from disk.";
    public override string Group => "Battlezone";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), null, new FilePathEditor { IsSave = false, Filter = "WAT files (*.wat)|*.wat|All files (*.*)|*.*" }, "Path to the .WAT file."),
        PortSpec.Any("stream", "An alternative to 'path': a stream of WAT bytes (e.g. from a Standard In source)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = OutputSpecs;

    internal static IReadOnlyList<PortSpec> OutputSpecs = BuildOutputSpecs();

    /// <summary>
    /// All-null outputs for the soft-fail passthrough: every output port is null so conditional
    /// flows can detect the empty input (the node shows blue rather than red).
    /// </summary>
    private static IReadOnlyDictionary<string, object?> EmptyOutputs()
    {
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var spec in OutputSpecs) outputs[spec.Name] = null;
        return outputs;
    }

    private static IReadOnlyList<PortSpec> BuildOutputSpecs()
    {
        var specs = new List<PortSpec>
        {
            new PortSpec("template", typeof(RawContent), "Original bytes for round-tripping."),
            new PortSpec("version", typeof(int)),
            new PortSpec("width", typeof(int)),
            new PortSpec("height", typeof(int)),
            new PortSpec("gridMinX", typeof(int)), new PortSpec("gridMinZ", typeof(int)),
            new PortSpec("gridMaxX", typeof(int)), new PortSpec("gridMaxZ", typeof(int)),
            new PortSpec("waterIndex", typeof(IPlugField2D<byte>), "Per-cluster water layer index (0 = no water)."),
        };
        for (int i = 0; i < WatFile.MaxWaterLayers; i++)
        {
            specs.Add(new PortSpec($"layerHeight{i}", typeof(float), $"Water layer {i} height."));
            specs.Add(new PortSpec($"layerDamage{i}", typeof(float), $"Water layer {i} damage per second."));
            specs.Add(new PortSpec($"waterTexture{i}", typeof(string), $"Water layer {i} texture name."));
            specs.Add(new PortSpec($"bumpTexture{i}", typeof(string), $"Water layer {i} bump texture name."));
            specs.Add(new PortSpec($"waterVel{i}", typeof(float), $"Water layer {i} animation velocity."));
            specs.Add(new PortSpec($"bumpVel{i}", typeof(float), $"Water layer {i} bump animation velocity."));
            specs.Add(new PortSpec($"waterDir{i}", typeof(int), $"Water layer {i} animation direction (0-3)."));
            specs.Add(new PortSpec($"waterRepeat{i}", typeof(int), $"Water layer {i} animation repeat count."));
            specs.Add(new PortSpec($"bumpDir{i}", typeof(int), $"Water layer {i} bump direction (0-3)."));
            specs.Add(new PortSpec($"bumpRepeat{i}", typeof(int), $"Water layer {i} bump repeat count."));
            specs.Add(new PortSpec($"doReflect{i}", typeof(bool), $"Water layer {i} reflectivity."));
        }
        return specs;
    }

    public override Node Create() => new WatImportNode(this);
}