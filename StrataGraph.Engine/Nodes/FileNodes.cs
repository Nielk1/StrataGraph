using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Reports whether a path exists as a file. Its "path" input is the usual settable slot (inline, a pin to a
/// global, or a wire), so the tested path can come from any of those sources; the result is one boolean per path.
/// </summary>
public sealed class FileExistsNode : Node
{
    internal FileExistsNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        ctx.TryGetInput<object>("path", out var paths);
        var exists = Broadcast.Map(typeof(bool), [paths],
            cell => cell[0] is string path && !string.IsNullOrWhiteSpace(path) && File.Exists(path), cancellation);
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["exists"] = exists });
    }
}

/// <summary>
/// The "file.exists" node type: tests whether a path exists as a file, emitting one boolean per path.
/// </summary>
[NodeExport]
public sealed class FileExistsNodeType : NodeType
{
    public FileExistsNodeType() : base("file.exists") { }

    public override string Name => "File Exists";
    public override string Group => "Sources";
    public override string? Description =>
        "Tests each path for an existing file, preserving the input shape. The path is settable (browse, pin to a global, or wire).";
    public override string? PaletteDescription => "File Exists: test paths at any rank.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(AnyRank<string>), "", new FilePathEditor(),
            "The path to test: set it inline (browse), pin it to a global, or wire it."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("exists", typeof(bool), "True when the path exists as a file."),
    };

    public override Node Create() => new FileExistsNode(this);
}

/// <summary>
/// Reports whether a path exists as a directory. Its "path" input is the usual settable slot (inline, a pin to
/// a global, or a wire); the result is one boolean per path.
/// </summary>
public sealed class DirectoryExistsNode : Node
{
    internal DirectoryExistsNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        ctx.TryGetInput<object>("path", out var paths);
        var exists = Broadcast.Map(typeof(bool), [paths],
            cell => cell[0] is string path && !string.IsNullOrWhiteSpace(path) && Directory.Exists(path), cancellation);
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["exists"] = exists });
    }
}

/// <summary>
/// The "file.directory.exists" node type: tests whether a path exists as a directory, emitting one boolean per path.
/// </summary>
[NodeExport]
public sealed class DirectoryExistsNodeType : NodeType
{
    public DirectoryExistsNodeType() : base("file.directory.exists") { }

    public override string Name => "Directory Exists";
    public override string Group => "Sources";
    public override string? Description =>
        "Tests each path for an existing directory, preserving the input shape. The path is settable (browse, pin to a global, or wire).";
    public override string? PaletteDescription => "Directory Exists: test paths at any rank.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(AnyRank<string>), "", new FilePathEditor { IsDirectory = true },
            "The path to test: set it inline (browse), pin it to a global, or wire it."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("exists", typeof(bool), "True when the path exists as a directory."),
    };

    public override Node Create() => new DirectoryExistsNode(this);
}