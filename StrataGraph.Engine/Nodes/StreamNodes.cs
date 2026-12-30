using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// The host's standard streams, supplied by the process host (the CLI sets these from its console). The
/// engine stays UI-independent: a <see cref="StandardInputStreamNode"/> reads <see cref="StandardInput"/> when
/// it is non-null, and reports null (blue) when it is not — so the same workflow is a no-op source in the editor
/// and a live pipe in the CLI. The host owns the lifecycle; the engine only consumes it.
/// </summary>
public static class StandardStreams
{
    /// <summary>
    /// The process's standard input as a readable stream, or null when the host has not supplied one (UI mode).
    /// The CLI sets this to <see cref="Console.OpenStandardInput"/> so a Standard In node can read a piped stream.
    /// </summary>
    public static Stream? StandardInput { get; set; }

    /// <summary>
    /// The process's standard output as a writable stream, or null when the host has not supplied one. A
    /// "write to stdout" output destination uses this; the CLI sets it to <see cref="Console.OpenStandardOutput"/>.
    /// </summary>
    public static Stream? StandardOutput { get; set; }
}

/// <summary>
/// The process's standard input as a workflow source — a "fire hose of bytes" feeding the graph. In CLI mode the
/// host supplies <see cref="StandardStreams.StandardInput"/>, so this node yields a live stream; in UI mode it is
/// null, and the node reports <see cref="Node.MarkNulled"/> (blue) so downstream null/coalesce flow control works.
/// </summary>
public sealed class StandardInputStreamNode : Node
{
    internal StandardInputStreamNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var stream = StandardStreams.StandardInput;
        if (stream is null)
        {
            // No console to read in UI mode: pass null on so Coalesce/IsNull deaden the path (blue).
            MarkNulled("No standard input available (UI mode).");
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["stream"] = null });
        }
        MarkSuccess();
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["stream"] = new StreamValue(stream) });
    }
}

/// <summary>The type of a <see cref="StandardInputStreamNode"/>: a named output carrying the standard-input stream.</summary>
[NodeExport]
public sealed class StandardInputStreamNodeType : NodeType, INamedOutputNodeType
{
    public StandardInputStreamNodeType() : base("io.stdin") { }

    public override string Name => "Standard In";
    public override string Group => "Streams";
    public override string? Description =>
        "The process's standard input as a stream (a fire hose of bytes). Null (blue) in UI mode; a live pipe in CLI mode.";

    public string NameParameter => "name";
    public string ValueOutput => "stream";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("name", typeof(string), "stdin", new TextEditor(), "The name of this workflow output (used by the runner and by sub-workflows)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.Any("stream", "The standard-input stream (null in UI mode)."),
    };

    public override Node Create() => new StandardInputStreamNode(this);
}

/// <summary>
/// Flow control: whether a stream input actually carries bytes. Emits false when the stream is null or empty,
/// true otherwise — letting a workflow branch on "did anything arrive on the pipe?" without inspecting the bytes.
/// </summary>
public sealed class StreamHasContentNode : Node
{
    internal StreamHasContentNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        ctx.TryGetInput<object>("stream", out var streams);
        var hasContent = Broadcast.Map(typeof(bool), [streams],
            cell => cell[0] is StreamValue stream && stream.HasContent, cancellation);
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["hasContent"] = hasContent });
    }
}

/// <summary>The type of a <see cref="StreamHasContentNode"/>: StreamValue[*] -> Bool[*].</summary>
[NodeExport]
public sealed class StreamHasContentNodeType : NodeType
{
    public StreamHasContentNodeType() : base("io.stream.hascontent") { }

    public override string Name => "Stream Has Content";
    public override string Group => "Streams";
    public override string? Description => "Whether a stream input actually carries bytes (false when null or empty).";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("stream", typeof(StreamValue), "One or more streams to test."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("hasContent", typeof(bool)),
    };

    public override Node Create() => new StreamHasContentNode(this);
}
/// <summary>
/// Writes a stream (or an <see cref="ISavable"/>, which is convertible to one) to a file path, or to the
/// process's standard output when the path is empty or <c>-</c>. This is the stream-side mirror of
/// <see cref="SaveFileNode"/>: where Save File persists a self-contained <see cref="ISavable"/> payload, this
/// node persists a byte stream — the "fire hose" — to wherever the host directs it.
/// </summary>
public sealed class StreamSaveNode : Node
{
    internal StreamSaveNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();

        // Resolve the bytes to write: prefer an explicit stream, fall back to an ISavable (converted to a stream).
        Stream source;
        if (ctx.TryGetInput<StreamValue>("stream", out var streamValue) && streamValue is { } sv)
            source = sv.Stream;
        else if (ctx.TryGetInput<ISavable>("content", out var savable) && savable is not null)
            source = new MemoryStream(savable.ToBytes(), writable: false);
        else
            throw new NodeConfigurationException(this, "Neither a 'stream' nor a savable 'content' input was provided.");

        var path = ctx.TryGetInput<string>("path", out var p) ? p : null;
        var writeToStdout = string.IsNullOrWhiteSpace(path) || path == "-";

        if (writeToStdout)
        {
            var stdout = StandardStreams.StandardOutput;
            if (stdout is null)
                throw new NodeConfigurationException(this, "No standard output available to write the stream to.");
            source.CopyTo(stdout);
            stdout.Flush();
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["path"] = "-" });
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var writeTask = Task.Run(() =>
        {
            cancellation.ThrowIfCancellationRequested();
            using var file = File.Create(path);
            source.CopyTo(file);
        }, cancellation);
        return CompleteAsync(writeTask, path);
    }

    private static async ValueTask<IReadOnlyDictionary<string, object?>> CompleteAsync(Task writeTask, string path)
    {
        await writeTask.ConfigureAwait(false);
        return new Dictionary<string, object?>(StringComparer.Ordinal) { ["path"] = path };
    }
}

/// <summary>The type of a <see cref="StreamSaveNode"/>: writes a stream (or savable) to a path or stdout.</summary>
[NodeExport]
public sealed class StreamSaveNodeType : NodeType
{
    public StreamSaveNodeType() : base("io.stream.save") { }

    public override string Name => "Stream Save";
    public override string Group => "Streams";
    public override string? Description =>
        "Writes a stream (or a savable value) to a file path, or to standard output when the path is empty or '-'.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.Any("stream", "The stream to write (a fire hose of bytes)."),
        new PortSpec("content", typeof(ISavable), "An alternative to 'stream': a self-contained savable payload."),
        new PortSpec("path", typeof(string), null, new FilePathEditor { IsSave = true, Filter = "All files (*.*)|*.*" },
            "Output file path; empty or '-' writes to standard output."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), "The path the stream was written to ('-' for standard output)."),
    };

    public override Node Create() => new StreamSaveNode(this);
}