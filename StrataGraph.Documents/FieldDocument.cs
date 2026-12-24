namespace StrataGraph.Documents;

/// <summary>Single-writer document. Pass snapshots to background workers, then commit on the owning thread.</summary>
public sealed class FieldDocument
{
    internal readonly List<Field> Items = [];
    private readonly List<Edit> _history = [];
    private int _cursor;
    private long _state, _saved, _next;
    internal Edit? Active;
    internal byte[]? OriginalTer;
    public bool HasTerrain => OriginalTer != null;
    public IReadOnlyList<Field> Fields => Items.AsReadOnly();
    public bool Dirty => _state != _saved;
    public bool CanUndo => _cursor > 0;
    public bool CanRedo => _cursor < _history.Count;
    public long Revision { get; private set; }
    public event EventHandler? Changed;

    public static FieldDocument NewHeight(int width, int height)
    {
        var doc = new FieldDocument();
        var spec = new Descriptor(Guid.NewGuid(), "Terrain", "Height", "core.elevation", new Domain("Samples"), width, height, "f32");
        doc.Items.Add(new Field(spec, new float[height, width]));
        return doc;
    }

    public Field Find(string key)
    {
        var hits = Items.Where(f => f.Path == key || f.Spec.Name == key || f.Spec.Id.ToString() == key).ToList();
        return hits.Count == 1 ? hits[0] : throw new InvalidOperationException($"Expected one field for '{key}', found {hits.Count}.");
    }
    public string Unique(string group, string name)
    {
        var result = name;
        for (int i = 2; Items.Any(f => f.Spec.Group == group && f.Spec.Name == result); i++) result = $"{name} {i}";
        return result;
    }
    internal void Idle()
    {
        if (Active != null) throw new InvalidOperationException("Finish the active edit first.");
    }
    internal void Saved() => _saved = _state;
    internal void Imported() => _state = ++_next;
    public Edit Begin(string label, long? expectedRevision = null)
    {
        Idle();
        if (expectedRevision != null && expectedRevision != Revision)
            throw new InvalidOperationException("Document changed during evaluation. Run the workflow again.");
        return Active = new Edit(this, label, _state);
    }
    internal void Finish(Edit edit)
    {
        Active = null;
        if (!edit.Modified) return;
        _history.RemoveRange(_cursor, _history.Count - _cursor);
        _history.Add(edit);
        if (_history.Count > 64) _history.RemoveAt(0);
        _cursor = _history.Count;
        edit.After = ++_next;
        Notify(edit.After);
    }
    public void Undo()
    {
        Idle();
        if (!CanUndo) return;
        var edit = _history[--_cursor];
        edit.Reverse();
        Notify(edit.Before);
    }
    public void Redo()
    {
        Idle();
        if (!CanRedo) return;
        var edit = _history[_cursor++];
        edit.Replay();
        Notify(edit.After);
    }
    private void Notify(long state)
    {
        _state = state;
        Revision++;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Live writes with rollback. One shadow copy per touched tile, swapped on undo and redo.</summary>
public sealed class Edit : IDisposable
{
    private const int Tile = 32;
    private readonly FieldDocument _doc;
    private readonly Dictionary<(Field field, int x, int y), Array> _tiles = [];
    private readonly List<Field> _added = [];
    internal long Before { get; }
    internal long After { get; set; }
    public string Label { get; }
    internal bool Modified => _added.Count + _tiles.Count > 0;
    internal Edit(FieldDocument doc, string label, long before) => (_doc, Label, Before) = (doc, label, before);

    private void Check()
    {
        if (_doc.Active != this) throw new InvalidOperationException("Edit is closed.");
    }
    public Field Add(string group, string name, object data, Domain? domain = null, string semantic = "core.field",
        bool reference = false) => AddOwned(group, name, Samples.Copy(data), domain ?? new Domain("Samples"), semantic, reference);
    internal Field AddOwned(string group, string name, Array data, Domain domain, string semantic,
        bool reference = false, string? slot = null) => Attach(new Field(new Descriptor(Guid.NewGuid(), group, name,
            semantic, domain, data.GetLength(1), data.GetLength(0), Samples.Codec(data.GetType().GetElementType()!).Name,
            reference, null, slot), data));
    public Field Quantize(Field source, int levels, double minimum, double step)
    {
        Check();
        if (!_doc.Items.Contains(source)) throw new ArgumentException("Missing source.");
        return Attach(new Field(source.Spec with {
            Id = Guid.NewGuid(), Group = "Preview", Name = _doc.Unique("Preview", $"{source.Spec.Name} · {levels} levels"),
            Format = "f64", Derived = new(source.Spec.Id, levels, minimum, step), TerSlot = null, Reference = false
        }, null, source));
    }
    private Field Attach(Field field)
    {
        Check();
        if (_doc.Items.Any(f => f.Path == field.Path)) throw new ArgumentException($"Duplicate field {field.Path}.");
        _doc.Items.Add(field);
        _added.Add(field);
        return field;
    }
    private void Writable(Field field)
    {
        Check();
        if (!field.Editable || !_doc.Items.Contains(field)) throw new InvalidOperationException("Field is read-only or missing.");
    }
    public void Set(Field field, int x, int y, object value)
    {
        Writable(field);
        if (!field.Contains(x, y)) throw new ArgumentOutOfRangeException(nameof(x));
        if (value.GetType() != field.ElementType || (field.ElementType.IsEnum && !Enum.IsDefined(field.ElementType, value)))
            throw new ArgumentException($"Expected a valid {field.Spec.Format} value.");
        if (Equals(field[x, y], value)) return;
        Capture(field, x / Tile * Tile, y / Tile * Tile);
        field.Data.SetValue(value, y, x);
        field.Stamp++;
    }
    public void Replace(Field field, Array replacement)
    {
        Writable(field);
        if (field.Data.GetType() != replacement.GetType() || replacement.GetLength(0) != field.Height ||
            replacement.GetLength(1) != field.Width) throw new ArgumentException($"Shape or type mismatch for {field.Path}.");
        if (field.ElementType.IsEnum)
            foreach (var value in replacement)
                if (!Enum.IsDefined(field.ElementType, value!)) throw new ArgumentException("Undefined enum value.");
        for (int y = 0; y < field.Height; y += Tile)
            for (int x = 0; x < field.Width; x += Tile) Capture(field, x, y);
        Array.Copy(replacement, field.Data, replacement.Length);
        field.Stamp++;
    }
    private void Capture(Field field, int x, int y)
    {
        if (_added.Contains(field) || _tiles.ContainsKey((field, x, y))) return;
        var tile = Array.CreateInstance(field.ElementType, Math.Min(Tile, field.Height-y), Math.Min(Tile, field.Width-x));
        Copy(field, x, y, tile, false);
        _tiles.Add((field,x,y), tile);
    }
    private static void Copy(Field field, int x, int y, Array tile, bool restore)
    {
        var w = tile.GetLength(1);
        for (int i = 0; i < tile.GetLength(0); i++)
        {
            var offset = (y+i)*field.Width + x;
            if (restore) Array.Copy(tile, i*w, field.Data, offset, w);
            else Array.Copy(field.Data, offset, tile, i*w, w);
        }
    }
    private void Swap()
    {
        foreach (var key in _tiles.Keys.ToArray())
        {
            var (field,x,y) = key;
            var old = _tiles[key];
            var current = Array.CreateInstance(field.ElementType, old.GetLength(0), old.GetLength(1));
            Copy(field,x,y,current,false);
            Copy(field,x,y,old,true);
            _tiles[key] = current;
            field.Stamp++;
        }
    }
    internal void Reverse()
    {
        Swap();
        _doc.Items.RemoveRange(_doc.Items.Count - _added.Count, _added.Count);
    }
    internal void Replay()
    {
        _doc.Items.AddRange(_added);
        Swap();
    }
    public void Commit() { Check(); _doc.Finish(this); }
    public void Dispose()
    {
        if (_doc.Active != this) return;
        Reverse();
        _doc.Active = null;
    }
}
