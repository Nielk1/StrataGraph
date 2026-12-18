using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Writes a <see cref="ISavable"/> payload to a file path (creating any missing parent directories). This is
/// the generic "save" end of the produce/save split: any node that yields a savable value (a serialized .TER
/// file, and later images) can be persisted by this one node, keeping "what to produce" separate from
/// "where to write it".
/// </summary>
public sealed class SaveFileNode : Node
{
    internal SaveFileNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        // Resolve the payload: an explicit stream wins when present, otherwise a savable ISavable content.
        // A stream is converted to bytes the same way an ISavable is, so the write path is identical.
        byte[] bytes;
        string? suggestedExtension = null;
        if (ctx.TryGetInput<Types.StreamValue>("stream", out var streamValue) && streamValue is { } sv)
        {
            using var buffer = new MemoryStream();
            sv.Stream.CopyTo(buffer);
            bytes = buffer.ToArray();
        }
        else if (ctx.TryGetInput<ISavable>("content", out var content) && content is not null)
        {
            bytes = content.ToBytes();
            suggestedExtension = content.SuggestedExtension;
        }
        else
        {
            throw new NodeConfigurationException(this, "Neither a 'stream' nor a savable 'content' input was provided.");
        }

        var path = ctx.GetInput<string>("path");
        if (string.IsNullOrWhiteSpace(path))
            throw new NodeConfigurationException(this, "The 'path' input is empty.");

        // If the caller gave no extension, apply the payload's conventional one (e.g. ".ter").
        if (string.IsNullOrEmpty(Path.GetExtension(path)) && !string.IsNullOrEmpty(suggestedExtension))
            path = path + "." + suggestedExtension;

        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var writeTask = Task.Run(() =>
        {
            cancellation.ThrowIfCancellationRequested();
            File.WriteAllBytes(path, bytes);
        }, cancellation);

        return CompleteAsync(writeTask, path);
    }

    private static async ValueTask<IReadOnlyDictionary<string, object?>> CompleteAsync(Task writeTask, string path)
    {
        await writeTask.ConfigureAwait(false);
        return new Dictionary<string, object?>(StringComparer.Ordinal) { ["path"] = path };
    }
}

/// <summary>The "file.save" node type: writes a savable value's bytes to a file path.</summary>
[NodeExport]
public sealed class SaveFileNodeType : NodeType
{
    public SaveFileNodeType() : base("file.save") { }

    public override string Name => "Save File";
    public override string? Description =>
        "Writes a savable value (its bytes) to a file path, creating any missing parent directories. The generic save end of the produce/save split — works for a serialized .TER file (and any other ISavable).";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.Any("stream", "An alternative to 'content': a stream of bytes to write (a fire hose)."),
        new PortSpec("content", typeof(ISavable), "The savable content to write (e.g. a serialized .TER file)."),
        new PortSpec("path", typeof(string), null, new FilePathEditor { IsSave = true, Filter = "All files (*.*)|*.*" }, "Output file path."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), "The path the file was written to."),
    };

    public override Node Create() => new SaveFileNode(this);
}