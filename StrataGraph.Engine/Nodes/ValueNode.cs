using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;

namespace StrataGraph.Engine.Nodes;

/// <summary>A node that provides a constant value from its single "value" parameter.</summary>
public sealed class ValueNode : Node
{
    internal ValueNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var value = ctx.GetInput("value");
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value });
    }
}

/// <summary>The type of a <see cref="ValueNode"/> for values of type <typeparamref name="T"/>.</summary>
public sealed class ValueNodeType<T> : NodeType
{
    private readonly string _name;

    public ValueNodeType(string id) : this(id, null) { }

    public ValueNodeType(string id, string? name = null) : base(id)
    {
        _name = name ?? $"Value ({TypeDisplay.Name(typeof(T))})";
    }

    public override string Name => _name;
    public override string Group => "Values";
    public override string? Description => "A constant value, set via the 'value' parameter or bound to a global input.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("value", typeof(T), default(T), ValueEditors.EditorFor(typeof(T)), "A constant value; wire a source, set it inline, or pin it to a global."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("value", typeof(T)),
    };

    public override Node Create() => new ValueNode(this);
}

/// <summary>
/// The node-registration factory for Value nodes: a value node is emitted for every value-able data
/// type (string, bool, the integral/float scalars, and enums) that appears on a registered node's
/// ports and does not already have one. This replaces the old hard-coded value list and the per-type
/// <c>[NodeFactory]</c> with a single, fully dynamic rule (see <see cref="NodeRegistrationAttribute"/>).
/// </summary>
public static class ValueNodeRegistration
{
    /// <summary>The stable id for a value-able type ("value." + qualifier), or null when the type is not offered as a value node.</summary>
    public static string? IdFor(Type type) => type switch
    {
        _ when type == typeof(string) => "value.string",
        _ when type == typeof(bool) => "value.bool",
        _ when type == typeof(int) => "value.int",
        _ when type == typeof(float) => "value.float",
        _ when type == typeof(double) => "value.double",
        _ when type.IsEnum => "value." + type.Name.ToLowerInvariant(),
        _ => null,
    };

    [NodeRegistration]
    public static IEnumerable<NodeType> Register(ISet<string> existingIds, Type[] inputTypes, Type[] outputTypes)
    {
        foreach (var type in inputTypes.Concat(outputTypes).Distinct())
        {
            var id = IdFor(type);
            if (id is null || existingIds.Contains(id)) continue;
            yield return (NodeType)Activator.CreateInstance(typeof(ValueNodeType<>).MakeGenericType(type), id)!;
        }
    }
}
