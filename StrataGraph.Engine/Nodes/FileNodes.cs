using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;

namespace StrataGraph.Engine.Nodes;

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
        new PortSpec("path", typeof(string), "", new FilePathEditor(),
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
        new PortSpec("path", typeof(string), "", new FilePathEditor { IsDirectory = true },
            "The path to test: set it inline (browse), pin it to a global, or wire it."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("exists", typeof(bool), "True when the path exists as a directory."),
    };

    public override Node Create() => new DirectoryExistsNode(this);
}