namespace StrataGraph.Engine.Core;

/// <summary>
/// A named workflow input (e.g. a file path or a numeric setting) that can be pinned
/// from the UI or the command line. Node parameters bind to it via a <see cref="GlobalReference"/>.
/// </summary>
/// <remarks>
/// The owning <see cref="Graph"/> back-pointer keeps the pins consistent: <see cref="Name"/> and
/// <see cref="DataType"/> setters route through the graph (renaming re-points every pin that binds to
/// this variable; retyping coerces the value and resets the editor), so a global can never be left
/// half-renamed with dangling references.
/// </remarks>
public sealed class GlobalVariable
{
    private string _nameValue = "";
    private Type _dataType = typeof(string);
    private object? _value;

    /// <summary>Optional plain-text guidance for this input, independent of its type, value and editor.</summary>
    public string? Description { get; set; }

    /// <summary>
    /// The owning graph (assigned by <see cref="Graph.AddGlobal"/>); null while the variable is detached
    /// (e.g. after the editor removed it). A detached variable's name/type edits are plain stores — they
    /// no longer re-point pins because nothing references the variable any more.
    /// </summary>
    public Graph? Owner { get; set; }

    /// <summary>The backing field, reachable inside the assembly so <see cref="Graph.RenameGlobal"/> can rename without re-triggering the validating public setter.</summary>
    internal string NameStorage
    {
        get => _nameValue;
        set => _nameValue = value ?? "";
    }

    /// <summary>
    /// The global's name — the key node pins bind through (compared ordinally). Setting it on an
    /// attached variable renames it through the owning graph, which re-points every
    /// <see cref="GlobalReference"/> pin across all of its nodes; a detached variable simply stores
    /// the new name.
    /// </summary>
    /// <exception cref="ArgumentException">The new name is empty/whitespace, or already taken.</exception>
    public string Name
    {
        get => _nameValue;
        set
        {
            var next = value ?? "";
            if (string.IsNullOrWhiteSpace(next))
                throw new ArgumentException("Global name must not be empty.", nameof(value));
            if (Owner is { } graph)
            {
                graph.RenameGlobal(_nameValue, next);
            }
            else if (!string.Equals(_nameValue, next, StringComparison.Ordinal))
            {
                _nameValue = next;
            }
        }
    }

    /// <summary>
    /// Bound globals inherit the concrete input type. An unbound global may be retyped explicitly.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    /// <exception cref="FormatException">The current value cannot be read as the new type.</exception>
    public Type DataType
    {
        get => _dataType;
        set
        {
            var next = value ?? throw new ArgumentNullException(nameof(value));
            if (Owner is { } graph)
            {
                graph.ChangeGlobalType(this, next);
            }
            else
            {
                Retype(next);
            }
        }
    }

    /// <summary>The global's current value (always consistent with <see cref="DataType"/> once set through the property).</summary>
    public object? Value
    {
        get => _value;
        set => _value = value;
    }

    /// <summary>
    /// Coerce the current value before committing the type and its default editor.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="newType"/> is null.</exception>
    /// <exception cref="FormatException">The current value cannot be read as <paramref name="newType"/>.</exception>
    public void Retype(Type newType)
    {
        ArgumentNullException.ThrowIfNull(newType);
        var binding = Owner?.Binding(Name);
        if (binding != null && binding.Value.Type != newType)
            throw new InvalidOperationException($"Global '{Name}' inherits its type from its inputs.");
        var next = _value is string { Length: 0 } && newType.IsValueType
            ? Activator.CreateInstance(newType) : CoerceValue(_value, newType);
        _dataType = newType;
        Value = next;
        Editor = binding?.Editor ?? ValueEditors.EditorFor(_dataType);
    }

    /// <summary>
    /// Coerces a value to a global's type the way every other coercion site does (the CLI runner, the
    /// workflow runner): enum names parse case-insensitively, numbers to an enum take their numeric
    /// value, and everything else goes through <see cref="ValueConvert"/>.
    /// </summary>
    private static object? CoerceValue(object? value, Type type)
    {
        if (value is null) return null;
        if (type.IsInstanceOfType(value)) return value;
        if (type.IsEnum)
            return value is string enumName
                ? Enum.Parse(type, enumName, ignoreCase: true)
                : Enum.ToObject(type, Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
        return ValueConvert.Change(value, type);
    }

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

    /// <summary>
    /// The name of the global this pin binds to. Settable so a rename can re-point the pin in place
    /// (<see cref="Graph.RenameGlobal"/>); the engine resolves pins by an ordinal name comparison, so
    /// a rename that does not re-point every pin would leave them dangling.
    /// </summary>
    /// <exception cref="ArgumentException">The new name is empty/whitespace.</exception>
    public string Name { get; set; }

    public override string ToString() => "$" + Name;
}
