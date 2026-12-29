using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Shared plumbing for the <c>string.*</c> family. Every node here declares its value port
/// <c>String[*]</c> (<see cref="AnyRank{T}"/> over a <see cref="string"/> element), so one node serves a
/// single string, a <c>string[]</c>, a <c>string[,]</c> and a string plug field alike: the operation is
/// applied element-wise and the result comes back at the input's rank (see <see cref="StringValues"/>).
/// </summary>
internal static class StringOps
{
    /// <summary>
    /// Applies <paramref name="operation"/> to every element of the "value" input and reports the result on
    /// each named output. A null or absent input yields null on every output â€” null keeps flowing through
    /// the graph instead of aborting the run (the engine's null-as-data convention).
    /// </summary>
    public static IReadOnlyDictionary<string, object?> Map(
        EvaluationContext ctx, CancellationToken cancellation, Func<string?, string?> operation,
        params string[] outputs)
    {
        cancellation.ThrowIfCancellationRequested();
        var value = ctx.TryGetInput<object>("value", out var input) ? input : null;
        return Report(outputs, StringValues.Map(value, operation));
    }

    /// <summary>Reports the same value on each named output.</summary>
    public static IReadOnlyDictionary<string, object?> Report(string[] outputs, object? value)
    {
        var results = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var name in outputs)
            results[name] = value;
        return results;
    }

    /// <summary>Reads a string parameter slot (an inline value, a pin to a global, or a wire) as text.</summary>
    public static string? Param(EvaluationContext ctx, string name)
        => ctx.TryGetInput<object>(name, out var value) && value is not null ? value.ToString() : null;

    /// <summary>Reads a string-array parameter slot (an inline array, a single string, or a wire) as a list.</summary>
    public static string[]? ParamArray(EvaluationContext ctx, string name)
    {
        if (!ctx.TryGetInput<object>(name, out var value) || value is null) return null;
        return value is global::System.Array array
            ? array.Cast<object?>().Select(e => e?.ToString() ?? string.Empty).ToArray()
            : new[] { value.ToString() ?? string.Empty };
    }

    /// <summary>The separators <c>Split Path</c> uses when none are given: the platform's own.</summary>
    public static string[] DefaultPathSeparators { get; } = new[]
    {
        Path.DirectorySeparatorChar.ToString(),
        Path.AltDirectorySeparatorChar.ToString(),
    };

    /// <summary>
    /// Flattens a rank-agnostic value to its elements in row-major order, so a scalar yields one element, a
    /// <c>T[]</c> its elements, and a <c>T[,]</c> its rows in order. Null elements become the empty string â€”
    /// this is the "one value per element" view the join and split nodes need.
    /// </summary>
    public static string[] Flatten(object? value)
    {
        if (value is null) return Array.Empty<string>();
        var shape = Types.PlugField.ShapeOf(value);
        if (shape.Length == 0)
            return new[] { (string?)Types.PlugField.ScalarOf(value) ?? string.Empty };

        var parts = new List<string>();
        var index = new int[shape.Length];
        long total = 1;
        foreach (var length in shape) total *= length;
        for (long n = 0; n < total; n++)
        {
            parts.Add((string?)Types.PlugField.IndexAt(value, index) ?? string.Empty);
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        return parts.ToArray();
    }
}

/// <summary>
/// The shared base of the <c>string.*</c> family: the palette group every one of them lives in ("Text"),
/// alongside the existing "To String" and "String Preview" nodes.
/// </summary>
public abstract class StringNodeType : NodeType
{
    protected StringNodeType(string id) : base(id) { }

    public override string Group => "Text";
}

/// <summary>
/// The shared base of the <c>string.*</c> nodes whose value ports are all <c>String[*]</c>: one node
/// serves a single string, a <c>string[]</c>, a <c>string[,]</c> and a string plug field alike, applying
/// its operation element-wise and reporting the result at the input's rank (see <see cref="StringValues"/>).
/// </summary>
public abstract class StringRankNode : StringNodeType
{
    protected StringRankNode(string id) : base(id) { }
}

/// <summary>
/// Renders any value as a short, human-readable string: scalars via their own <c>ToString</c>; arrays,
/// plug fields and images as their type and shape (e.g. "Float32[2,3]", "Image 64×64 · rgb24"); null as
/// "null". This is a preview helper â€” it describes a value's type and size rather than serialising every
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

    /// <summary>The "Element[m,n,â€¦]" description of a plug field, or false when it is not one.</summary>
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

// -- The string family ------------------------------------------------------------------------------
//
// Every node below declares its value port String[*] (AnyRank<string>), so one node serves a single
// string, a string[], a string[,] and a string plug field alike: the operation is applied element-wise
// and the result comes back at the input's rank. Nodes that produce something that is NOT one string per
// input element (Split Path, Split Strings) declare a concrete port instead â€” their output shape is fixed
// by what they do, not by the input's rank.

/// <summary>
/// Splits a path into its segments: <c>a\b\c.txt</c> becomes <c>[a, b, c.txt]</c>. The separator defaults
/// to the platform's path separators and can be overridden with the "separators" parameter. A
/// <c>String[*]</c> input is split element-wise, yielding one flat <c>string[]</c> holding every input's
/// segments in order.
/// </summary>
public sealed class SplitPathNode : Node
{
    internal SplitPathNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var separators = StringOps.ParamArray(ctx, "separators");
        if (separators is null || separators.Length == 0)
            separators = StringOps.DefaultPathSeparators;
        var value = ctx.TryGetInput<object>("value", out var input) ? input : null;
        // Every element is split, then all of the elements' segments are concatenated into one flat
        // array in input order - the contract the node type documents and its string[] port promises.
        var parts = StringOps.Flatten(value)
            .SelectMany(s => s.Split(separators, StringSplitOptions.None))
            .ToArray();
        return ValueTask.FromResult(StringOps.Report(new[] { "parts" }, parts));
    }
}

/// <summary>The "string.path.split" node type: a path in, its segments out as a <c>string[]</c>.</summary>
[NodeExport]
public sealed class SplitPathNodeType : StringNodeType
{
    public SplitPathNodeType() : base("string.path.split") { }

    public override string Name => "Split Path";
    public override string? Description =>
        "Breaks a path into its segments (a string[]): a\\b\\c.txt becomes [a, b, c.txt]. Separators default to " +
        "the platform's path separators and can be overridden. A String[*] input is split element-wise, yielding " +
        "one flat array holding every input's segments in order.";

    public override IReadOnlyList<PortSpec> Inputs
    {
        get
        {
            return new[]
            {
                PortSpec.AnyRank("value", typeof(string), "The path(s) to split (String[*])."),
                new PortSpec("separators", typeof(string[]), Array.Empty<string>(), null,
                    "Optional separators (e.g. \"\\\\\" or \"/\"); empty means the platform's path separators."),
            };
        }
    }

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("parts", typeof(string[]), "The path segments, in order."),
    };

    public override Node Create() => new SplitPathNode(this);
}

/// <summary>
/// The "string.path.join" node type: a list of path segments in, one path out. The segments are
/// combined with the platform's directory separator character. A String[*] input is joined
/// element-wise (one path per element, reported back at the input's rank).
/// </summary>
[NodeExport]
public sealed class JoinPathNodeType : StringNodeType
{
    public JoinPathNodeType() : base("string.path.join") { }

    public override string Name => "Join Path";
    public override string? Description =>
        "Combines path segments into one path using the platform's directory separator character. A String[*] " +
        "input is joined element-wise, yielding one path per element at the input's rank.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "The path segments to combine (String[*])."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), "The joined path, at the input's rank."),
    };

    public override Node Create() => new JoinPathNode(this);
}

/// <summary>The "string.path.directory" node type: one path in, its directory out (same rank).</summary>
[NodeExport]
public sealed class PathDirectoryNodeType : StringNodeType
{
    public PathDirectoryNodeType() : base("string.path.directory") { }

    public override string Name => "Path Directory";
    public override string? Description =>
        "Returns the directory portion of each path element (Path.GetDirectoryName), keeping the input's rank. " +
        "Null elements stay null.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "The path(s) (String[*])."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), "The directory part(s), at the input's rank."),
    };

    public override Node Create() => new PathDirectoryNode(this);
}

/// <summary>The "string.path.filename" node type: one path in, its file name (with extension) out.</summary>
[NodeExport]
public sealed class PathFilenameNodeType : StringNodeType
{
    public PathFilenameNodeType() : base("string.path.filename") { }

    public override string Name => "Path Filename";
    public override string? Description =>
        "Returns the file name portion of each path element (Path.GetFileName, extension included), keeping the " +
        "input's rank. Null elements stay null.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "The path(s) (String[*])."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), "The file name(s), at the input's rank."),
    };

    public override Node Create() => new PathFilenameNode(this);
}

/// <summary>The "string.path.extension" node type: one path in, its extension out ("" when there is none).</summary>
[NodeExport]
public sealed class PathExtensionNodeType : StringNodeType
{
    public PathExtensionNodeType() : base("string.path.extension") { }

    public override string Name => "Path Extension";
    public override string? Description =>
        "Returns each path element's extension including the leading dot (Path.GetExtension); an element with no " +
        "extension yields the empty string. Null elements stay null.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "The path(s) (String[*])."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("extension", typeof(string), "The extension(s), at the input's rank."),
    };

    public override Node Create() => new PathExtensionNode(this);
}
/// <summary>The "string.path.basename" node type: one path in, its base name (no extension) out.</summary>
[NodeExport]
public sealed class PathFileNameWithoutExtensionNodeType : StringNodeType
{
    public PathFileNameWithoutExtensionNodeType() : base("string.path.basename") { }

    public override string Name => "Path Base Name";
    public override string? Description =>
        "Returns each path element's file name without its extension (Path.GetFileNameWithoutExtension), keeping " +
        "the input's rank. Null elements stay null.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "The path(s) (String[*])."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("name", typeof(string), "The base name(s), at the input's rank."),
    };

    public override Node Create() => new PathFileNameWithoutExtensionNode(this);
}

/// <summary>The "string.path.fullpath" node type: one path in, its fully qualified path out.</summary>
[NodeExport]
public sealed class PathGetFullPathNodeType : StringNodeType
{
    public PathGetFullPathNodeType() : base("string.path.fullpath") { }

    public override string Name => "Path Full Path";
    public override string? Description =>
        "Returns each path element's fully qualified path (Path.GetFullPath), keeping the input's rank. Null " +
        "elements stay null.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "The path(s) (String[*])."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), "The fully qualified path(s), at the input's rank."),
    };

    public override Node Create() => new PathGetFullPathNode(this);
}

/// <summary>The "string.path.tempfilename" node type: a unique temporary file path is produced per element.</summary>
[NodeExport]
public sealed class PathGetTempFileNameNodeType : StringNodeType
{
    public PathGetTempFileNameNodeType() : base("string.path.tempfilename") { }

    public override string Name => "Path Temp File Name";
    public override string? Description =>
        "Creates a unique temporary file path per element (Path.GetTempFileName). The input value is ignored — the " +
        "element count determines how many paths are produced, and the input's rank is preserved.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "Determines the element count (String[*]); its content is ignored."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), "The temporary file path(s), at the input's rank."),
    };

    public override Node Create() => new PathGetTempFileNameNode(this);
}

/// <summary>
/// The "string.path.changeextension" node type: each path element's extension is replaced by the given
/// one (Path.ChangeExtension), keeping the input's rank. An empty/unset extension removes the extension
/// entirely; a leading dot is optional (".txt" and "txt" are equivalent).
/// </summary>
[NodeExport]
public sealed class PathChangeExtensionNodeType : StringNodeType
{
    public PathChangeExtensionNodeType() : base("string.path.changeextension") { }

    public override string Name => "Path Change Extension";
    public override string? Description =>
        "Replaces each path element's extension with the given one (Path.ChangeExtension), keeping the " +
        "input's rank. An empty or unset extension removes the extension; a leading dot is optional.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "The path(s) (String[*])."),
        new PortSpec("extension", typeof(string), string.Empty, null,
            "The new extension (with or without a leading dot); empty removes the extension."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), "The changed path(s), at the input's rank."),
    };

    public override Node Create() => new PathChangeExtensionNode(this);
}

/// <summary>The "string.join" node type: joins flattened elements with an optional separator.</summary>
[NodeExport]
public sealed class JoinStringsNodeType : StringNodeType
{
    public JoinStringsNodeType() : base("string.join") { }

    public override string Name => "Join Strings";
    public override string? Description =>
        "Joins every element of the input (a scalar yields one element, an array its elements) into one string, " +
        "optionally with a separator between them.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "The string(s) to join (String[*])."),
        new PortSpec("separator", typeof(string), string.Empty, null, "The separator placed between elements."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("text", typeof(string), "The joined string."),
    };

    public override Node Create() => new JoinStringsNode(this);
}

/// <summary>The "string.split" node type: splits each element on a separator into a flat string[].</summary>
[NodeExport]
public sealed class SplitStringsNodeType : StringNodeType
{
    public SplitStringsNodeType() : base("string.split") { }

    public override string Name => "Split Strings";
    public override string? Description =>
        "Splits every element on the given separator, yielding one flat string[] holding all of the pieces in order.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "The string(s) to split (String[*])."),
        new PortSpec("separator", typeof(string), string.Empty, null, "The separator to split on."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("parts", typeof(string[]), "The pieces, in order."),
    };

    public override Node Create() => new SplitStringsNode(this);
}

/// <summary>The "string.concat" node type: concatenates two String[*] values element-wise.</summary>
[NodeExport]
public sealed class ConcatStringsNodeType : StringNodeType
{
    public ConcatStringsNodeType() : base("string.concat") { }

    public override string Name => "Concat Strings";
    public override string? Description =>
        "Concatenates two String[*] values element-wise (null elements are treated as the empty string). When one " +
        "side is a scalar it is broadcast across the other side's elements.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "The first string or strings (String[*])."),
        PortSpec.AnyRank("other", typeof(string), "The second string or strings (String[*])."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("text", typeof(string), "The concatenation, at the first input's rank."),
    };

    public override Node Create() => new ConcatStringsNode(this);
}

/// <summary>The "string.trim" node type: trims whitespace from both ends of each element.</summary>
[NodeExport]
public sealed class TrimStringsNodeType : StringNodeType
{
    public TrimStringsNodeType() : base("string.trim") { }

    public override string Name => "Trim";
    public override string? Description =>
        "Removes leading and trailing whitespace from every element, keeping the input's rank. Null elements stay null.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "The string(s) to trim (String[*])."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("text", typeof(string), "The trimmed string(s), at the input's rank."),
    };

    public override Node Create() => new TrimStringsNode(this);
}

/// <summary>The "string.trimstart" node type: trims whitespace from the start of each element.</summary>
[NodeExport]
public sealed class TrimStartStringsNodeType : StringNodeType
{
    public TrimStartStringsNodeType() : base("string.trimstart") { }

    public override string Name => "Trim Start";
    public override string? Description =>
        "Removes leading whitespace from every element, keeping the input's rank. Null elements stay null.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "The string(s) to trim (String[*])."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("text", typeof(string), "The trimmed string(s), at the input's rank."),
    };

    public override Node Create() => new TrimStartStringsNode(this);
}

/// <summary>The "string.trimend" node type: trims whitespace from the end of each element.</summary>
[NodeExport]
public sealed class TrimEndStringsNodeType : StringNodeType
{
    public TrimEndStringsNodeType() : base("string.trimend") { }

    public override string Name => "Trim End";
    public override string? Description =>
        "Removes trailing whitespace from every element, keeping the input's rank. Null elements stay null.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(string), "The string(s) to trim (String[*])."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("text", typeof(string), "The trimmed string(s), at the input's rank."),
    };

    public override Node Create() => new TrimEndStringsNode(this);
}
// -- The node implementations ---------------------------------------------------------------------

/// <summary>
/// Shared plumbing for the string.path.* nodes that apply a single operation to each path element:
/// the element-wise map is written once (<see cref="StringOps.Map"/> over <see cref="StringValues.Map"/>)
/// and each node supplies only the operation. Outputs are reported under every plausible name so the
/// node's declared output port always resolves.
/// </summary>
internal abstract class StringPathNodeBase : Node
{
    internal StringPathNodeBase(NodeType type) : base(type) { }

    /// <summary>The element-wise operation to apply to each path element (null in, null out).</summary>
    protected abstract string? Apply(string? element);

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
        => ValueTask.FromResult(StringOps.Map(ctx, cancellation, Apply, "path", "text", "extension", "name"));
}

/// <summary>The string.path.join node: joins the flattened elements with the platform separator.</summary>
internal sealed class JoinPathNode : Node
{
    internal JoinPathNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var value = ctx.TryGetInput<object>("value", out var input) ? input : null;
        // Every element is a path; joining is the inverse of Split Path — the segments of one element
        // are recombined with the platform's directory separator.
        var joined = StringOps.Flatten(value).Length == 0
            ? (object?)null
            : string.Join(Path.DirectorySeparatorChar.ToString(), StringOps.Flatten(value));
        return ValueTask.FromResult(StringOps.Report(new[] { "path" }, joined));
    }
}

internal sealed class PathDirectoryNode : StringPathNodeBase
{
    internal PathDirectoryNode(NodeType type) : base(type) { }
    protected override string? Apply(string? element) => element is null ? null : Path.GetDirectoryName(element);
}

internal sealed class PathFilenameNode : StringPathNodeBase
{
    internal PathFilenameNode(NodeType type) : base(type) { }
    protected override string? Apply(string? element) => element is null ? null : Path.GetFileName(element);
}

internal sealed class PathExtensionNode : StringPathNodeBase
{
    internal PathExtensionNode(NodeType type) : base(type) { }
    protected override string? Apply(string? element) => element is null ? null : Path.GetExtension(element);
}

internal sealed class PathFileNameWithoutExtensionNode : StringPathNodeBase
{
    internal PathFileNameWithoutExtensionNode(NodeType type) : base(type) { }
    protected override string? Apply(string? element) => element is null ? null : Path.GetFileNameWithoutExtension(element);
}

internal sealed class PathGetFullPathNode : StringPathNodeBase
{
    internal PathGetFullPathNode(NodeType type) : base(type) { }
    protected override string? Apply(string? element) => element is null ? null : Path.GetFullPath(element);
}

/// <summary>The string.path.tempfilename node: one unique temp file path per input element.</summary>
internal sealed class PathGetTempFileNameNode : Node
{
    internal PathGetTempFileNameNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var value = ctx.TryGetInput<object>("value", out var input) ? input : null;
        // The element count comes from the input's shape; a scalar yields one path, an array one per element.
        var paths = StringOps.Flatten(value).Select(_ => Path.GetTempFileName()).ToArray();
        return ValueTask.FromResult(StringOps.Report(new[] { "path" }, paths));
    }
}

/// <summary>
/// The string.path.changeextension node: replaces each element's extension with the "extension" parameter
/// (Path.ChangeExtension). The parameter is read once — it is a single value broadcast across the elements,
/// like the separator on the join/split nodes — while the map preserves the input's rank (null in, null out).
/// </summary>
internal sealed class PathChangeExtensionNode : Node
{
    internal PathChangeExtensionNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // Path.ChangeExtension takes the extension with or without a leading dot. Unlike the raw BCL
        // call, an empty or unset extension removes the extension here: a null extension stays null so
        // Path.ChangeExtension strips it, and an empty string is normalised to null first (left as ""
        // the BCL would yield "file." with a dangling dot).
        var extension = StringOps.Param(ctx, "extension");
        if (extension is not null && extension.Length == 0) extension = null;
        return ValueTask.FromResult(StringOps.Map(ctx, cancellation,
            element => element is null ? null : Path.ChangeExtension(element, extension), "path"));
    }
}
/// <summary>The string.join node: joins every element (flattened) with the separator parameter.</summary>
internal sealed class JoinStringsNode : Node
{
    internal JoinStringsNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var value = ctx.TryGetInput<object>("value", out var input) ? input : null;
        var separator = StringOps.Param(ctx, "separator") ?? string.Empty;
        var joined = value is null ? null : string.Join(separator, StringOps.Flatten(value));
        return ValueTask.FromResult(StringOps.Report(new[] { "text" }, joined));
    }
}

/// <summary>The string.split node: splits every element on the separator into one flat string[].</summary>
internal sealed class SplitStringsNode : Node
{
    internal SplitStringsNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var value = ctx.TryGetInput<object>("value", out var input) ? input : null;
        var separator = StringOps.Param(ctx, "separator") ?? string.Empty;
        var parts = value is null
            ? Array.Empty<string>()
            : StringOps.Flatten(value)
                .SelectMany(s => s.Split(separator, StringSplitOptions.None))
                .ToArray();
        return ValueTask.FromResult(StringOps.Report(new[] { "parts" }, parts));
    }
}

/// <summary>The string.concat node: concatenates two String[*] values element-wise.</summary>
internal sealed class ConcatStringsNode : Node
{
    internal ConcatStringsNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var first = ctx.TryGetInput<object>("value", out var a) ? a : null;
        var second = ctx.TryGetInput<object>("other", out var b) ? b : null;
        if (first is null && second is null)
            return ValueTask.FromResult(StringOps.Report(new[] { "text" }, (string?)null));

        // Flatten both sides; the result follows the first input's rank (broadcast when one side is scalar).
        var left = StringOps.Flatten(first);
        var right = StringOps.Flatten(second);
        var count = Math.Max(left.Length, right.Length);
        var result = new string[count];
        for (var i = 0; i < count; i++)
            result[i] = (i < left.Length ? left[i] : string.Empty) + (i < right.Length ? right[i] : string.Empty);
        return ValueTask.FromResult(StringOps.Report(new[] { "text" }, result));
    }
}

/// <summary>The string.trim / trimstart / trimend nodes: whitespace trimming, element-wise.</summary>
internal sealed class TrimStringsNode : Node
{
    internal TrimStringsNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
        => ValueTask.FromResult(StringOps.Map(ctx, cancellation, s => s?.Trim(), "text"));
}

internal sealed class TrimStartStringsNode : Node
{
    internal TrimStartStringsNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
        => ValueTask.FromResult(StringOps.Map(ctx, cancellation, s => s?.TrimStart(), "text"));
}

internal sealed class TrimEndStringsNode : Node
{
    internal TrimEndStringsNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
        => ValueTask.FromResult(StringOps.Map(ctx, cancellation, s => s?.TrimEnd(), "text"));
}
