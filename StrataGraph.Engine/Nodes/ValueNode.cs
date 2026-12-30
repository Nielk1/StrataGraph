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
    public ValueNodeType(string id, string? name) : this(id, name, ValueEditors.EditorFor(typeof(T))) { }

    public ValueNodeType(string id, string? name, IValueEditor editor) : base(id)
    {
        _name = name ?? $"Value ({TypeDisplay.Name(typeof(T))})";
        object? initial = editor is FilePathEditor ? string.Empty : default(T);
        Inputs = [new PortSpec("value", typeof(T), initial, editor, "A constant value. Set it inline, wire it or pin it to a global.")];
    }

    public override string Name => _name;
    public override string Group => "Values";
    public override string? Description => "A constant value, set via the 'value' parameter or bound to a global input.";
    public override IReadOnlyList<PortSpec> Inputs { get; }
    public override IReadOnlyList<PortSpec> Outputs { get; } = [new PortSpec("value", typeof(T))];
    public override Node Create() => new ValueNode(this);
}

/// <summary>Generate one plain value per editable scalar and one per distinct specialized input editor.</summary>
public static class ValueNodeRegistration
{
    public static bool CanProvideEditor(Type? type) => ValueEditors.Supports(type);

    public static string? IdFor(Type type) => CanProvideEditor(type) ? "value." + TypeDisplay.Id(type) : null;

    public static string? IdFor(Type type, IValueEditor? editor)
    {
        var id = IdFor(type);
        if (id == null || editor == null || editor.VariantId == ValueEditors.EditorFor(type).VariantId)
            return id;
        return id + "." + editor.VariantId;
    }

    [NodeRegistration]
    public static IEnumerable<NodeType> Register(ISet<string> existingIds, Type[] inputTypes, Type[] outputTypes, PortSpec[] inputs)
    {
        foreach (var type in inputTypes.Concat(outputTypes).Distinct())
        {
            var id = IdFor(type);
            if (id == null || existingIds.Contains(id)) continue;
            yield return (NodeType)Activator.CreateInstance(typeof(ValueNodeType<>).MakeGenericType(type), id)!;
        }

        foreach (var slot in inputs.Where(s => s.Editor != null))
        {
            var id = IdFor(slot.LiteralType, slot.Editor);
            if (id == null || id == IdFor(slot.LiteralType) || existingIds.Contains(id)) continue;
            var name = $"Value ({TypeDisplay.Name(slot.LiteralType)} · {slot.Editor!.Label})";
            yield return (NodeType)Activator.CreateInstance(typeof(ValueNodeType<>).MakeGenericType(slot.LiteralType),
                id, name, slot.Editor)!;
        }
    }
}
