namespace StrataGraph.Documents;

/// <summary>Single-writer document. Pass snapshots to background workers, then commit on the owning thread.</summary>
public sealed partial class FieldDocument
{
    internal readonly List<Field> Items = [];
    private readonly List<Edit> _history = [];
    private int _cursor;
    private long _state, _saved, _next;
    internal Edit? Active;
    internal readonly List<DocumentRun> Jobs = [];
    public IReadOnlyList<DocumentRun> Runs => Jobs.AsReadOnly();
    public DocumentRun? RunOf(Field field) => Jobs.FirstOrDefault(job => job.Id == field.Spec.RunId);
    public bool HasTemplates => Jobs.Any(job => job.HasTemplate);
    public string UniqueRun(string label)
    {
        if (label.Contains('/') || string.IsNullOrWhiteSpace(label))
            throw new ArgumentException("Enter a group name without a slash.");
        string title = label;
        for (int i=2; Jobs.Any(j => j.Title == title) || Items.Any(f => f.Spec.Group == title || f.Spec.Group.StartsWith(title+"/",StringComparison.Ordinal)); i++)
            title = $"{label} ({i})";
        return title;
    }
    public bool CanReplace(Field source, Field target) => source != target && source.Editable && target.Editable &&
        Items.Contains(source) && Items.Contains(target) && source.Width == target.Width && source.Height == target.Height &&
        (source.ElementType == target.ElementType || (source.Numeric && target.Numeric));
    public void ReplaceFrom(Field source, Field target)
    {
        if (!CanReplace(source,target)) throw new InvalidOperationException("Select compatible, editable fields of equal dimensions.");
        using var edit = Begin($"Replace {target.Path} from {source.Path}");
        Array data = source.Data;
        if (source.ElementType != target.ElementType)
        {
            data = Array.CreateInstance(target.ElementType,source.Height,source.Width);
            for (int y=0; y<source.Height; y++)
                for (int x=0; x<source.Width; x++)
                    data.SetValue(Samples.ConvertNumber(target.ElementType,source.Number(x,y)),y,x);
        }
        edit.Replace(target,data);
        edit.Commit();
    }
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
public sealed partial class Edit : IDisposable
{
    private const int Tile = 32;
    private readonly FieldDocument _doc;
    private readonly Dictionary<(Field field, int x, int y), Array> _tiles = [];
    private readonly List<Field> _added = [];
    private readonly List<DocumentRun> _runs = [];
    private readonly Dictionary<Guid,DocumentRun> _metadata = [];
    public void SetScale(Field source, double spacing, double granularity)
    {
        Check();
        if (!_doc.Items.Contains(source) || !double.IsFinite(spacing) || spacing <= 0 ||
            !double.IsFinite(granularity) || granularity <= 0) throw new ArgumentException("Enter positive finite scale values.");
        var root = source.Root;
        var group = root.Spec.RunId is Guid id ? _doc.Items.Where(f => f.Spec.RunId == id && !f.Live).ToList() : [root];
        var factor = spacing/root.Spec.Domain.VertexSpacing;
        foreach (var field in _doc.Items)
        {
            if (field.Live && group.Contains(field.Sources[0]))
                group.Add(field);
            if (!group.Contains(field)) continue;
            var d = field.Spec.Domain;
            var next = d with { X=d.X*factor, Z=d.Z*factor, Dx=d.Dx*factor, Dz=d.Dz*factor, Granularity=granularity };
            if (!double.IsFinite(next.X+next.Z+next.Dx+next.Dz) || next.Dx == 0 || next.Dz == 0)
                throw new ArgumentException("Scale is outside the supported range.");
            ChangeProperties(field,field.Spec with { Domain=next });
        }
        if (_doc.RunOf(root) is { } job)
        {
            var values = job.Scalars.Select(s => s.Semantic switch
            {
                SurfaceCalibration.SpacingRole => s with { Text=Samples.Format(spacing), Type=nameof(Double) },
                SurfaceCalibration.GranularityRole => s with { Text=Samples.Format(granularity), Type=nameof(Double) },
                _ => s
            }).ToArray();
            _metadata.TryAdd(job.Id,job);
            _doc.Jobs[_doc.Jobs.IndexOf(job)] = job with { Scalars=values };
        }
    }
    internal void AddRun(DocumentRun run)
    {
        Check();
        _doc.Jobs.Add(run);
        _runs.Add(run);
    }
    internal long Before { get; }
    internal long After { get; set; }
    public string Label { get; }
    internal bool Modified => _removed != null || _properties.Count > 0 || _added.Count + _tiles.Count + _runs.Count > 0;
    internal Edit(FieldDocument doc, string label, long before) => (_doc, Label, Before) = (doc, label, before);

    private void Check()
    {
        if (_doc.Active != this) throw new InvalidOperationException("Edit is closed.");
    }
    public Field Add(string group, string name, object data, Domain? domain = null, string semantic = "core.field",
        bool reference = false) => AddOwned(group, name, Samples.Copy(data), domain ?? new Domain("Samples"), semantic, reference);
    public Field AddSnapshot(string group,string name,Field source,bool reference=false)
    {
        var copy = source.Spec with {
            Id=Guid.NewGuid(), Group=group, Name=name, Reference=reference,
            RunId=null, Binding=null, Derived=null, Recipe=null
        };
        return Attach(new Field(copy,source.Snapshot()));
    }
    internal Field AddOwned(string group, string name, Array data, Domain domain, string semantic,
        bool reference = false, Guid? runId = null) => Attach(new Field(new Descriptor(Guid.NewGuid(), group, name,
            semantic, domain, data.GetLength(1), data.GetLength(0), Samples.Codec(data.GetType().GetElementType()!).Name,
            reference, null, null, runId), data));
    public Field Quantize(Field source, int levels, double minimum, double step, DocumentRun? run = null, string? name = null)
    {
        Check();
        if (!_doc.Items.Contains(source)) throw new ArgumentException("Missing source.");
        return Attach(new Field(source.Spec with {
            Id = Guid.NewGuid(), RunId = run?.Id, Group = run?.Title ?? "Preview", Name = name ?? _doc.Unique("Preview", $"{source.Spec.Name} · {levels} levels"),
            Format = "f64", Recipe = null, Derived = new(source.Spec.Id, levels, minimum, step), Binding = null, Reference = false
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
        field.Touch();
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
        field.Touch();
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
        SwapStructure();
        foreach (var field in _properties.Keys.ToList())
        {
            (field.Spec,_properties[field]) = (_properties[field],field.Spec);
            field.Touch();
        }
        foreach (var id in _metadata.Keys.ToArray())
        {
            int i = _doc.Jobs.FindIndex(job => job.Id == id);
            (_doc.Jobs[i],_metadata[id]) = (_metadata[id],_doc.Jobs[i]);
        }
        foreach (var key in _tiles.Keys.ToArray())
        {
            var (field,x,y) = key;
            var old = _tiles[key];
            var current = Array.CreateInstance(field.ElementType, old.GetLength(0), old.GetLength(1));
            Copy(field,x,y,current,false);
            Copy(field,x,y,old,true);
            _tiles[key] = current;
            field.Touch();
        }
    }
    internal void Reverse()
    {
        Swap();
        _doc.Jobs.RemoveRange(_doc.Jobs.Count-_runs.Count,_runs.Count);
        _doc.Items.RemoveRange(_doc.Items.Count - _added.Count, _added.Count);
    }
    internal void Replay()
    {
        _doc.Jobs.AddRange(_runs);
        _doc.Items.AddRange(_added);
        Swap();
    }
    public void Commit()
    {
        Check();
        // A failing dependent operation must roll the source edit back as well.
        foreach (var field in _doc.Items)
            if (field.Spec.Recipe != null) _ = field.Data;
        _doc.Finish(this);
    }
    public void Dispose()
    {
        if (_doc.Active != this) return;
        Reverse();
        _doc.Active = null;
    }
}
