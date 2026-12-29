using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// A file-path source node: the value-node analogue for a path. Like a <see cref="ValueNode"/>, it carries
/// a single settable "path" slot (an inline string, a pin to a global, or a wire) and emits it on its "path"
/// output. Its editor is a <see cref="FilePathEditor"/> so the UI shows a browse button with the node's
/// file-type filter — the same mechanism the import nodes use for their path plugs.
/// </summary>
public sealed class FilePathNode : Node
{
    internal FilePathNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // A path is data, not a hard requirement: an empty/unset slot yields null on the output (the
        // engine's null-as-data convention) rather than faulting, so a disconnected path simply passes null.
        var path = ctx.TryGetInput<string>("path", out var p) ? p : null;
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["path"] = path });
    }
}

/// <summary>
/// The "file.path" node type: a settable file-path source (the value-node analogue for a path). Its "path"
/// input is settable inline (a browse dialog with the node's filter), pinnable to a global, or wireable.
/// </summary>
[NodeExport]
public sealed class FilePathNodeType : NodeType
{
    public FilePathNodeType() : base("file.path") { }

    public override string Name => "File Path";
    public override string Group => "Sources";
    public override string? Description =>
        "A file-path source: a settable path (browse, pin to a global, or wire) emitted on the 'path' output. The value-node analogue for a path.";
    public override string? PaletteDescription => "File Path: a settable path source (browse, pin or wire).";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), "", new FilePathEditor { IsSave = false, Filter = "*" },
            "The file path: set it inline (browse), pin it to a global, or wire it."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), "The path."),
    };

    public override Node Create() => new FilePathNode(this);
}

/// <summary>
/// Reports whether a path exists as a file. Its "path" input is the usual settable slot (inline, a pin to a
/// global, or a wire), so the tested path can come from any of those sources; the result is a plain <see cref="bool"/>.
/// </summary>
public sealed class FileExistsNode : Node
{
    internal FileExistsNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var path = ctx.TryGetInput<string>("path", out var p) ? p : null;
        var exists = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["exists"] = exists });
    }
}

/// <summary>
/// The "file.exists" node type: tests whether a path exists as a file, emitting a <see cref="bool"/>.
/// </summary>
[NodeExport]
public sealed class FileExistsNodeType : NodeType
{
    public FileExistsNodeType() : base("file.exists") { }

    public override string Name => "File Exists";
    public override string Group => "Sources";
    public override string? Description =>
        "Tests whether a path exists as a file, emitting a Bool. The path is settable (browse, pin to a global, or wire).";
    public override string? PaletteDescription => "File Exists: whether a path is an existing file (Bool).";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), "", new FilePathEditor { IsSave = false, Filter = "*" },
            "The path to test: set it inline (browse), pin it to a global, or wire it."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("exists", typeof(bool), "True when the path exists as a file."),
    };

    public override Node Create() => new FileExistsNode(this);
}

/// <summary>
/// Reports whether a path exists as a directory. Its "path" input is the usual settable slot (inline, a pin to
/// a global, or a wire); the result is a plain <see cref="bool"/>.
/// </summary>
public sealed class DirectoryExistsNode : Node
{
    internal DirectoryExistsNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var path = ctx.TryGetInput<string>("path", out var p) ? p : null;
        var exists = !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["exists"] = exists });
    }
}

/// <summary>
/// The "file.directory.exists" node type: tests whether a path exists as a directory, emitting a <see cref="bool"/>.
/// </summary>
[NodeExport]
public sealed class DirectoryExistsNodeType : NodeType
{
    public DirectoryExistsNodeType() : base("file.directory.exists") { }

    public override string Name => "Directory Exists";
    public override string Group => "Sources";
    public override string? Description =>
        "Tests whether a path exists as a directory, emitting a Bool. The path is settable (browse, pin to a global, or wire).";
    public override string? PaletteDescription => "Directory Exists: whether a path is an existing directory (Bool).";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), "", new FilePathEditor { IsSave = false, Filter = "*" },
            "The path to test: set it inline (browse), pin it to a global, or wire it."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("exists", typeof(bool), "True when the path exists as a directory."),
    };

    public override Node Create() => new DirectoryExistsNode(this);
}