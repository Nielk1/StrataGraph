using Bz2SkyFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes.Battlezone;

/// <summary>
/// Reads a Battlezone II / BZCC chunked atmosphere file (<c>.SKY</c>) and exposes its chunk data as
/// typed outputs. The file's last-write time/length participate in the cache stamp. The legacy BZ2
/// <c>.ATM</c> format is a separate container parsed by <see cref="Bz2AtmFile.AtmFile"/> and is not
/// accepted here.
/// </summary>
public sealed class SkyImportNode : Node
{
    internal SkyImportNode(NodeType type) : base(type) { }

    /// <summary>
    /// All-null outputs for the soft-fail passthrough: every output port is null so conditional
    /// flows can detect the empty input (the node shows blue rather than red).
    /// </summary>
    private static IReadOnlyDictionary<string, object?> EmptyOutputs()
    {
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var spec in SkyImportNodeType.OutputSpecs) outputs[spec.Name] = null;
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
                throw new NodeConfigurationException(this, $"SKY file not found: {path}");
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
            var sky = SkyFile.Read(data!);
            cancellation.ThrowIfCancellationRequested();
            var outputs = new Dictionary<string, object?>(BuildOutputs(sky))
            {
                ["template"] = new RawContent(data!, "sky"),
                ["version"] = sky.Version,
                ["chunkCount"] = sky.Chunks.Count,
                ["data"] = sky.Data,
            };
            return (IReadOnlyDictionary<string, object?>)outputs;
        }, cancellation);

        return new ValueTask<IReadOnlyDictionary<string, object?>>(task);
    }

    public static IReadOnlyDictionary<string, object?> BuildOutputs(SkyFile sky)
    {
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        var info = sky.Info;
        outputs["skyFlags"] = sky.SkyFlags;
        outputs["fogColor"] = info is null ? null : PackColorValue(info.FogColor);
        outputs["fogStart"] = info?.FogStart;
        outputs["fogEnd"] = info?.FogEnd;
        outputs["visibilityRange"] = info?.VisibilityRange;
        outputs["sunColor"] = info is null ? null : PackColorValue(info.SunColor);
        outputs["ambientColor"] = info is null ? null : PackColorValue(info.AmbientColor);
        outputs["skyType"] = info?.SkyType;
        outputs["skyHeight"] = info?.SkyHeight;
        outputs["skyTextureName"] = info is null ? null : System.Text.Encoding.UTF8.GetString(info.SkyTextureName);
        outputs["sunTextureName"] = info is null ? null : System.Text.Encoding.UTF8.GetString(info.SunTextureName);
        outputs["skyModulate"] = info?.SkyModulate;
        outputs["tileSize"] = info?.TileSize;
        outputs["planetDistance"] = info?.PlanetDistance;
        outputs["planetAzim"] = info?.PlanetAzim;
        outputs["fogBreak"] = info?.FogBreak;
        outputs["sunSize"] = info?.SunSize;
        outputs["sunDistance"] = info?.SunDistance;
        return outputs;
    }

    /// <summary>Packs an engine <c>ColorValue</c> (four floats) into a 0xAARRGGBB <see cref="Vector4D{byte}"/>.</summary>
    private static Vector4D<byte> PackColorValue(ColorValue c) =>
        new((byte)Math.Clamp((int)(c.R * 255f), 0, 255),
            (byte)Math.Clamp((int)(c.G * 255f), 0, 255),
            (byte)Math.Clamp((int)(c.B * 255f), 0, 255),
            (byte)Math.Clamp((int)(c.A * 255f), 0, 255));
}

/// <summary>The "battlezone.sky.import" node type.</summary>
[NodeExport]
public sealed class SkyImportNodeType : NodeType
{
    public SkyImportNodeType() : base("battlezone.sky.import") { }

    public override string Name => "BZ2/BZCC SKY Import";
    public override string? Description => "Reads a Battlezone II / BZCC atmosphere (.SKY) file from disk.";
    public override string Group => "Battlezone";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), null, new FilePathEditor { IsSave = false, Filter = "SKY files (*.sky)|*.sky|All files (*.*)|*.*" }, "Path to the .SKY file."),
        PortSpec.Any("stream", "An alternative to 'path': a stream of SKY bytes (e.g. from a Standard In source)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = OutputSpecs;

    internal static IReadOnlyList<PortSpec> OutputSpecs = new[]
    {
        new PortSpec("template", typeof(RawContent), "Original bytes for round-tripping."),
        new PortSpec("version", typeof(int)),
        new PortSpec("chunkCount", typeof(int)),
        new PortSpec("data", typeof(SkyData), "The structure-first tree of decoded sub-structures (Info, Dome, Rain, Splash, Stars, Sprites, Fog, Mirror, Water, Bolt, Environment)."),
        new PortSpec("skyFlags", typeof(int)),
        new PortSpec("fogColor", typeof(Vector4D<byte>)),
        new PortSpec("fogStart", typeof(float)),
        new PortSpec("fogEnd", typeof(float)),
        new PortSpec("visibilityRange", typeof(float)),
        new PortSpec("sunColor", typeof(Vector4D<byte>)),
        new PortSpec("ambientColor", typeof(Vector4D<byte>)),
        new PortSpec("skyType", typeof(int)),
        new PortSpec("skyHeight", typeof(float)),
        new PortSpec("skyTextureName", typeof(string)),
        new PortSpec("sunTextureName", typeof(string)),
        new PortSpec("skyModulate", typeof(int)),
        new PortSpec("tileSize", typeof(float)),
        new PortSpec("planetDistance", typeof(float)),
        new PortSpec("planetAzim", typeof(float)),
        new PortSpec("fogBreak", typeof(float)),
        new PortSpec("sunSize", typeof(float)),
        new PortSpec("sunDistance", typeof(float)),
    };

    public override Node Create() => new SkyImportNode(this);
}