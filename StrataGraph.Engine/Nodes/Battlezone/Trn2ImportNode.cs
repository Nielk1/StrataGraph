using Bz1TrnFile;
using Bz2TrnFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;

namespace StrataGraph.Engine.Nodes.Battlezone;

public sealed class Trn2ImportNode : Node
{
    internal Trn2ImportNode(NodeType type) : base(type) { }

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
        else if (ctx.TryGetInput<bool>("useDefaults", out var useDefaults) && useDefaults)
        {
            return ValueTask.FromResult(BuildOutputs(new Trn2File()));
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
            cancellation.ThrowIfCancellationRequested();
            var trn = Trn2File.Read(data!);
            return (IReadOnlyDictionary<string, object?>)BuildOutputs(trn);
        }, cancellation);

        return new ValueTask<IReadOnlyDictionary<string, object?>>(task);
    }

    public static IReadOnlyDictionary<string, object?> BuildOutputs(Trn2File trn)
    {
        if (trn is null) throw new ArgumentNullException(nameof(trn));
        var outputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        outputs["Size/MetersPerGrid"] = trn.SizeMetersPerGrid;
        outputs["Size/HeightGranularity"] = trn.SizeHeightGranularity;

        return outputs;
    }

    /// <summary>
    /// All-null outputs for the soft-fail passthrough: every output port is null so conditional
    /// flows can detect the empty input (the node shows blue rather than red).
    /// </summary>
    private static IReadOnlyDictionary<string, object?> EmptyOutputs()
        => new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Size/MetersPerGrid"] = null,
            ["Size/HeightGranularity"] = null,
        };
}

/// <summary>The "battlezone.trn2.import" node type: reads a Battlezone <c>.TRN</c> configuration file.</summary>
[NodeExport]
public sealed class Trn2ImportNodeType : NodeType
{
    public Trn2ImportNodeType() : base("battlezone.trn2.import") { }

    public override string Name => "BZ2/BZCC TRN Import";
    public override string? Description => "Reads a Battlezone II .TRN mission/terrain configuration file as path-style Section/Key outputs.";
    public override string Group => "Battlezone";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), null, new FilePathEditor { IsSave = false, Filter = "TRN files (*.trn)|*.trn|All files (*.*)|*.*" }, "Path to the .TRN file."),
        PortSpec.Any("stream", "An alternative to 'path': a stream of TRN-file bytes (e.g. from a Standard In source)."),
        new PortSpec("useDefaults", typeof(bool), false, new BooleanEditor(), "Use format defaults when no TRN path or stream is supplied."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = BuildOutputSpecs();

    private static IReadOnlyList<PortSpec> BuildOutputSpecs()
    {
        var specs = new List<PortSpec>();
        specs.Add(new PortSpec("Size/MetersPerGrid", typeof(float), "Meters Per Grid in the [Size] section. Value is in BZ2 scale, even in BZCC."));
        specs.Add(new PortSpec("Size/HeightGranularity", typeof(float), "Height Granularity in the [Size] section. Value is in BZ2 scale, even in BZCC."));
        return specs;
    }

    public override Node Create() => new Trn2ImportNode(this);
}