using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Renders any value as a short, human-readable string: scalars via their own <c>ToString</c>; arrays,
/// plug fields and images as their type and shape (e.g. "Float32[2,3]", "Image 64×64 · rgb24"); null as
/// "null". This is a preview helper — it describes a value's type and size rather than serialising every
/// element, so it stays fast even for large maps.
/// </summary>
internal static class ValueToString
{
    /// <summary>A short, human-readable description of <paramref name="value"/>.</summary>
    public static string Render(object? value)
    {
        if (value is null) return "null";
        if (value is ImageMap8 img) return $"Image {img.W}×{img.H} · {img.Format}";
        if (value is global::System.Array arr)
            return $"{TypeDisplay.Name(arr.GetType().GetElementType()!)}[{Lengths(arr)}]";
        if (TryField(value, out string field)) return field;
        return value.ToString() ?? string.Empty;
    }

    private static string Lengths(global::System.Array arr)
    {
        int rank = arr.Rank;
        var parts = new string[rank];
        for (int i = 0; i < rank; i++) parts[i] = arr.GetLength(i).ToString();
        return string.Join(",", parts);
    }

    /// <summary>The "Element[m,n,…]" description of a plug field, or false when it is not one.</summary>
    private static bool TryField(object value, out string shape)
    {
        shape = string.Empty;
        foreach (var iface in value.GetType().GetInterfaces())
        {
            if (!iface.IsGenericType) continue;
            var def = iface.GetGenericTypeDefinition();
            if (def == typeof(IPlugField1D<>))
            { shape = $"{Elem(iface)}[{(int)iface.GetProperty("Length")!.GetValue(value)!}]"; return true; }
            if (def == typeof(IPlugField2D<>))
            { shape = $"{Elem(iface)}[{(int)iface.GetProperty("Rows")!.GetValue(value)!},{(int)iface.GetProperty("Cols")!.GetValue(value)!}]"; return true; }
            if (def == typeof(IPlugField3D<>))
            { shape = $"{Elem(iface)}[{(int)iface.GetProperty("D0")!.GetValue(value)!},{(int)iface.GetProperty("D1")!.GetValue(value)!},{(int)iface.GetProperty("D2")!.GetValue(value)!}]"; return true; }
        }
        return false;
    }

    private static string Elem(Type iface) => TypeDisplay.Name(iface.GetGenericArguments()[0]);
}

/// <summary>
/// Converts any value to a short, human-readable string: scalars via <c>ToString</c>; arrays, plug fields
/// and images as their type and shape. Null (or an absent value) passes through as null. A pure debugging
/// aid for seeing what a wire actually carries.
/// </summary>
public sealed class ToStringNode : Node
{
    internal ToStringNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var value = ctx.TryGetInput<object>("value", out var v) ? v : null;
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["text"] = value is null ? null : ValueToString.Render(value) });
    }
}

/// <summary>The "string.convert" node type: any value in, a short human-readable string out.</summary>
[NodeExport]
public sealed class ToStringNodeType : NodeType
{
    public ToStringNodeType() : base("string.convert") { }

    public override string Name => "To String";
    public override string Group => "Text";
    public override string? Description =>
        "Converts any value to a short, human-readable string: scalars via ToString; arrays, plug fields and images as their type and shape (e.g. \"Float32[2,3]\", \"Image 64×64 · rgb24\").";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.Any("value", "The value to describe as a string (any type)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("text", typeof(string), "A short, human-readable description of the value."),
    };

    public override Node Create() => new ToStringNode(this);
}
/// <summary>
/// Displays a string. In the editor the node shows it in a read-only strip and clicking opens a full-size
/// window (mirroring the image preview). It passes the text through unchanged so the string can also chain.
/// </summary>
public sealed class StringPreviewNode : Node
{
    internal StringPreviewNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var text = ctx.TryGetInput<string>("text", out var t) ? t : null;
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["text"] = text });
    }
}

/// <summary>The "string.preview" node type: a read-only text display (click it for a full-size window).</summary>
[NodeExport]
public sealed class StringPreviewNodeType : NodeType, IStringPreviewNodeType
{
    public StringPreviewNodeType() : base("string.preview") { }

    public string TextOutput => "text";

    public override string Name => "String Preview";
    public override string Group => "Text";
    public override string? Description =>
        "Shows the text on the node (click it for a full-size window) and passes it through unchanged.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("text", typeof(string), "The text to preview (e.g. from a To String node)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("text", typeof(string), "The same text, passed through."),
    };

    public override Node Create() => new StringPreviewNode(this);
}