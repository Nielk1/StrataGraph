namespace StrataGraph.Engine.Core;

/// <summary>A directed, typed link from an output port to an input port.</summary>
public sealed class Connection
{
    internal Connection(OutputPort source, InputPort target)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        Target = target ?? throw new ArgumentNullException(nameof(target));
    }

    public OutputPort Source { get; }
    public InputPort Target { get; }
    public Node SourceNode => Source.Owner;
    public Node TargetNode => Target.Owner;

    /// <summary>
    /// Optional editor waypoints for routing the wire: the canvas routes the connection through
    /// these points (in order) between the two plugs. Stored on the connection itself (not as
    /// nodes) so a workflow saved without support for them still loads — the wire keeps its
    /// endpoints and simply routes straight. Persisted as an array of x,y pairs in workflow files.
    /// </summary>
    public List<(double X, double Y)> Points { get; } = new();

    public override string ToString() => $"{Source.FullName} -> {Target.FullName}";
}
