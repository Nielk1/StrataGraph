using System.Globalization;
using StrataGraph.Engine.Types;

namespace StrataGraph.Documents;

public sealed partial class FieldDocument
{
    public IReadOnlyList<Field> IncludingDependents(IEnumerable<Field> selection)
    {
        var removing = selection.ToHashSet();
        if (removing.Any(f=>!Items.Contains(f))) throw new InvalidOperationException("Unknown field.");
        // A source always precedes its consumers, including across separate runs.
        foreach (var field in Items)
            if (field.Sources.Any(removing.Contains)) removing.Add(field);
        return Items.Where(removing.Contains).ToArray();
    }

    public void Delete(IEnumerable<Field> fields, Guid? runId = null, IEnumerable<string>? scalarNames = null, bool wholeRun = false)
    {
        Idle();
        var run = runId == null ? null : Jobs.Single(j=>j.Id==runId);
        var names = (scalarNames ?? []).ToHashSet();
        if (run == null && (wholeRun || names.Count != 0)) throw new ArgumentException("Select an import group.");
        var selected = wholeRun ? Items.Where(f=>f.Spec.RunId==runId) : fields;
        var removing = IncludingDependents(selected);
        if (!wholeRun && names.Count==0 && removing.Count==0) return;
        using var edit = Begin("Delete selection");
        edit.Remove(removing,run,names,wholeRun);
        edit.Commit();
    }

    public void UpdateParameters(Field field,IReadOnlyDictionary<string,string> changes)
    {
        Idle();
        if (!Items.Contains(field) || !field.Live || field.Spec.Reference) throw new InvalidOperationException("Select a live field.");
        var spec = field.Spec;
        if (field.Spec.Derived is { } q)
        {
            var culture = CultureInfo.InvariantCulture;
            var next = q with {
                Levels = changes.TryGetValue("Levels",out var count) ? int.Parse(count,culture) : q.Levels,
                Minimum = changes.TryGetValue("Minimum",out var min) ? double.Parse(min,culture) : q.Minimum,
                Step = changes.TryGetValue("Step",out var step) ? double.Parse(step,culture) : q.Step
            };
            if (changes.Keys.Any(k=>k is not ("Levels" or "Minimum" or "Step")) || next.Levels < 2 ||
                !(next.Step > 0) || !double.IsFinite(next.Minimum + (next.Levels-1)*next.Step))
                throw new ArgumentException("Enter at least two levels, a finite minimum and a positive finite step.");
            spec = spec with { Derived=next };
        }
        else spec = spec with { Recipe = spec.Recipe!.WithParameters(changes) };
        using var edit = Begin("Edit live field settings");
        edit.ChangeProperties(field,spec);
        edit.Commit();
    }
}

public sealed partial class Edit
{
    private readonly Dictionary<Field,Descriptor> _properties = [];
    private (Field[] Fields, DocumentRun[] Jobs)? _removed;

    internal Field Derive(LiveRecipe recipe, DocumentRun run, string name, object value)
    {
        var sources = recipe.Sources.Select(id=>_doc.Items.Single(f=>f.Spec.Id==id)).ToArray();
        var anchor = sources[0];
        if (!PlugField.TryShape(value,out int rank,out var element) || rank != 2 || element == null)
            throw new ArgumentException("Expected a 2D output.");
        var spec = anchor.Spec with { Id=Guid.NewGuid(), Group=run.Title, Name=name, RunId=run.Id,
            Format=Samples.Codec(element).Name, Binding=null, Reference=false, Derived=null, Recipe=recipe };
        return Attach(new Field(spec,null,inputs:sources));
    }

    public void SetTopology(Field field,string id)
    {
        Check();
        if (!_doc.Items.Contains(field) || !field.Numeric || string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Choose a numeric field and geometry ID.");
        if (field.Spec.Topology != id) ChangeProperties(field,field.Spec with { Topology=id });
    }

    internal void ChangeProperties(Field field, Descriptor next)
    {
        Check();
        _properties.TryAdd(field,field.Spec);
        field.Spec = next;
        field.Touch();
    }

    // Structural undo retains field references and order, without copying any samples.
    internal void Remove(IReadOnlyList<Field> removing, DocumentRun? run, HashSet<string> names, bool wholeRun)
    {
        Check();
        _removed = (_doc.Items.ToArray(),_doc.Jobs.ToArray());
        var affected = removing.Select(f=>f.Spec.RunId).ToHashSet();
        _doc.Items.RemoveAll(removing.Contains);
        if (run != null)
        {
            affected.Add(run.Id);
            if (wholeRun) _doc.Jobs.Remove(run);
            else _doc.Jobs[_doc.Jobs.IndexOf(run)] = run with
                { Scalars=run.Scalars.Where(s=>!names.Contains(s.Name)).ToArray() };
        }
        _doc.Jobs.RemoveAll(j=>affected.Contains(j.Id) && j.Scalars.Length==0 && !_doc.Items.Any(f=>f.Spec.RunId==j.Id));
    }

    private void SwapStructure()
    {
        if (_removed is not { } state) return;
        _removed = (_doc.Items.ToArray(),_doc.Jobs.ToArray());
        _doc.Items.Clear();
        _doc.Items.AddRange(state.Fields);
        _doc.Jobs.Clear();
        _doc.Jobs.AddRange(state.Jobs);
    }
}
