namespace StrataGraph.Engine.Core;

/// <summary>
/// A UI-agnostic descriptor of HOW a slot's inline value is presented and edited. It is attached to
/// the slot (see <see cref="PortSpec.Editor"/>) rather than derived from the data type, so the same
/// type (e.g. string) can be edited as plain text, a file path, a color, and so on. The engine only
/// carries the descriptor; the editor UI maps each concrete type to a control.
/// </summary>
public interface IValueEditor
{
    // Specialized editors may refine their identity for options that affect editing.
    string VariantId => TypeDisplay.Id(GetType());
    string Label => GetType().Name;
}

/// <summary>A plain text field.</summary>
public sealed class TextEditor : IValueEditor { }

/// <summary>A numeric field (integral or floating point).</summary>
public sealed class NumberEditor : IValueEditor { }

/// <summary>A yes/no toggle.</summary>
public sealed class BooleanEditor : IValueEditor { }

/// <summary>A dropdown over the enum's defined values.</summary>
public sealed class EnumEditor : IValueEditor { }

/// <summary>A color picker.</summary>
public sealed class ColorEditor : IValueEditor { }

/// <summary>A file path field with a browse dialog (open or save, optional file-type filter).</summary>
public sealed class FilePathEditor : IValueEditor
{
    /// <summary>Use a save dialog (true) instead of an open dialog (false).</summary>
    public bool IsSave { get; init; }

    /// <summary>Browse for a directory instead of a file.</summary>
    public bool IsDirectory { get; init; }

    /// <summary>Optional file-type filter (e.g. "TER files (*.ter)|*.ter").</summary>
    public string? Filter { get; init; }

    public string DialogFilter => string.IsNullOrWhiteSpace(Filter) || Filter == "*"
        ? "All files (*.*)|*.*" : Filter;

    // IDs follow the patterns, not localized dialog captions or registry scan order.
    private string[] Patterns => DialogFilter.Split('|').Where((_, i) => i % 2 == 1)
        .Where(p => p is not ("*" or "*.*")).ToArray();
    public string VariantId
    {
        get
        {
            if (IsDirectory) return "directory";
            var mode = IsSave ? "save" : "file";
            var patterns = Patterns;
            return patterns.Length == 0 ? mode : mode + "." + string.Join(",", patterns.Select(Uri.EscapeDataString));
        }
    }

    internal static FilePathEditor Merge(IEnumerable<FilePathEditor> editors)
    {
        var files = editors.ToArray();
        var filters = files.SelectMany(f => f.DialogFilter.Split('|').Chunk(2))
            .Where(pair => pair.Length == 2)
            .OrderBy(pair => pair[1] is "*" or "*.*")
            .ThenBy(pair => pair[1], StringComparer.Ordinal)
            .ThenBy(pair => pair[0], StringComparer.Ordinal)
            .DistinctBy(pair => pair[1]).SelectMany(pair => pair);
        return new FilePathEditor { IsSave = files[0].IsSave, IsDirectory = files[0].IsDirectory,
            Filter = string.Join("|", filters) };
    }

    public string Label => IsDirectory ? "Folder" : (IsSave ? "Save" : "Open") +
        (Patterns.Length == 0 ? " file" : " " + string.Join(", ", Patterns));
}

/// <summary>
/// A serializable description of an <see cref="IValueEditor"/>: just enough to round-trip the
/// editor through a workflow file (its kind, plus the file-path options). This is what
/// <see cref="GlobalVariable.Editor"/> is stored as, since <see cref="IValueEditor"/> instances are
/// runtime objects, not data.
/// </summary>
public sealed class EditorSpec
{
    public const string Text = "text";
    public const string Number = "number";
    public const string Boolean = "bool";
    public const string Enum = "enum";
    public const string Color = "color";
    public const string FilePath = "file";

    public string Kind { get; set; } = Text;
    public bool IsSave { get; set; }
    public bool IsDirectory { get; set; }
    public string? Filter { get; set; }

    /// <summary>The spec describing <paramref name="editor"/>; null when there is no editor to describe.</summary>
    public static EditorSpec? From(IValueEditor? editor) => editor switch
    {
        null => null,
        TextEditor => new EditorSpec { Kind = Text },
        NumberEditor => new EditorSpec { Kind = Number },
        BooleanEditor => new EditorSpec { Kind = Boolean },
        EnumEditor => new EditorSpec { Kind = Enum },
        ColorEditor => new EditorSpec { Kind = Color },
        FilePathEditor f => new EditorSpec { Kind = FilePath, IsSave = f.IsSave, IsDirectory = f.IsDirectory, Filter = f.Filter },
        _ => null,
    };

    /// <summary>The <see cref="IValueEditor"/> this spec describes (unknown kinds fall back to text).</summary>
    public IValueEditor ToEditor() => Kind switch
    {
        Number => new NumberEditor(),
        Boolean => new BooleanEditor(),
        Enum => new EnumEditor(),
        Color => new ColorEditor(),
        FilePath => new FilePathEditor { IsSave = IsSave, IsDirectory = IsDirectory, Filter = Filter },
        _ => new TextEditor(),
    };
}

/// <summary>Helpers for choosing a sensible editor for a data type.</summary>
public static class ValueEditors
{
    public static bool Supports(Type? type) => type != null &&
        (type == typeof(string) || type == typeof(object) || type == typeof(bool)
         || type == typeof(char) || type.IsEnum || ScalarTypes.IsNumber(type));

    /// <summary>A reasonable default editor for <paramref name="type"/> (falling back to text).</summary>
    public static IValueEditor EditorFor(Type type)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        if (type == typeof(string)) return new TextEditor();
        if (type == typeof(bool)) return new BooleanEditor();
        if (type.IsEnum) return new EnumEditor();
        if (ScalarTypes.IsNumber(type))
            return new NumberEditor();
        return new TextEditor();
    }
}