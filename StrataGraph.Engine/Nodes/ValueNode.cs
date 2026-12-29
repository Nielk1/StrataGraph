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
    /// <summary>
    /// Whether values of <paramref name="type"/> can be edited inline — i.e. the type is string, bool,
    /// an integral/float scalar, an enum, or <see cref="object"/> (the "Any" type: the editor treats an
    /// Any slot as text). This is the exact set the Value-node family covers, the set a global can carry
    /// through <see cref="StrataGraph.Engine.Core.ValueEditors"/>, and the set a saved workflow round-trips:
    /// the editor's global-type combo and the serializer's parameter parsing all go through this predicate,
    /// so the three lists can never drift apart. A boxed workflow's named outputs are Any-typed, so Any
    /// must be accepted or a loaded workflow silently loses every node whose output connects to an Any plug.
    /// </summary>
    public static bool CanProvideEditor(Type? type)
    {
        if (type is null) return false;
        if (type == typeof(string) || type == typeof(bool) || type == typeof(object)) return true;
        if (type.IsEnum) return true;
        if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte)
            || type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) || type == typeof(sbyte)
            || type == typeof(float) || type == typeof(double) || type == typeof(decimal) || type == typeof(char))
            return true;
        return false;
    }

    /// <summary>The stable id for a value-able type ("value." + qualifier), or null when the type is not offered as a value node.</summary>
    public static string? IdFor(Type type) => !CanProvideEditor(type)
        ? null
        : type switch
        {
            _ when type == typeof(string) => "value.string",
            _ when type == typeof(bool) => "value.bool",
            _ when type == typeof(int) => "value.int",
            _ when type == typeof(float) => "value.float",
            _ when type == typeof(double) => "value.double",
            _ => "value." + type.Name.ToLowerInvariant(),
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
