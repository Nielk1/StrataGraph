namespace StrataGraph.Engine.Core;

/// <summary>
/// A named workflow input (e.g. a file path or a numeric setting) that can be pinned
/// from the UI or the command line. Node parameters bind to it via a <see cref="GlobalReference"/>.
/// </summary>
public sealed class GlobalVariable
{
    public string Name { get; set; } = "";
    public Type DataType { get; set; } = typeof(string);
    public object? Value { get; set; }

    /// <summary>
    /// How the UI presents and edits this global's value, attached to the global the way
    /// <see cref="PortSpec.Editor"/> is attached to a slot. Null means "derive from <see cref="DataType"/>
    /// via <see cref="ValueEditors.EditorFor"/>" (so an enum global gets its dropdown, a number its field).
    /// It is normally copied from the port the global was pinned to, so a file-path global gets a
    /// browse button and an enum global lists its defined values instead of free text.
    /// </summary>
    public IValueEditor? Editor { get; set; }

    /// <summary>The effective editor for this global: <see cref="Editor"/> when set, otherwise the default for its type.</summary>
    public IValueEditor EffectiveEditor => Editor ?? ValueEditors.EditorFor(DataType);
}

/// <summary>A marker stored in a node parameter that binds it to a <see cref="GlobalVariable"/> by name.</summary>
public sealed class GlobalReference
{
    public GlobalReference(string name)
    {
        Name = string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("Global name must not be empty.", nameof(name)) : name;
    }

    public string Name { get; }

    public override string ToString() => "$" + Name;
}
