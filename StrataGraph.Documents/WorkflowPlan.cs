using Bz2TerFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.IO;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;

namespace StrataGraph.Documents;

/// <summary>Per-invocation bindings. No controls, paths or mutable document buffers enter the graph template.</summary>
public sealed class WorkflowPlan
{
    private readonly FieldDocument _doc;
    private readonly Field? _active;
    private readonly DocumentRun? _run;
    private readonly long _revision;
    public Graph Graph { get; }
    public Dictionary<string, Field?> Inputs { get; } = new(StringComparer.Ordinal);
    public string Name => Graph.Name ?? Graph.Category.ToString();

    public WorkflowPlan(FieldDocument doc,Field? active,Graph template,DocumentRun? run = null)
    {
        doc.Idle();
        _doc = doc;
        _revision = doc.Revision;
        _active = active;
        _run = run == null ? (active == null ? null : doc.RunOf(active)) :
            doc.Runs.Single(r => r.Id == run.Id);
        Graph = template.Clone();
        var scope = doc.Fields.Where(f => f.Spec.RunId == _run?.Id).ToList();
        foreach (var g in Graph.Globals)
        {
            if (Graph.Category == WorkflowCategory.Importer) continue;
            var text = _run?.Value(g.Name);
            if (text != null) g.Value = Parse(g.DataType,text);
        }
        foreach (var n in Graph.Nodes.OfType<DocumentFieldNode>())
        {
            string key = n.GetValue<string>("field");
            if (key == "@template") continue;
            bool Match(Field f) => f.Spec.Id.ToString() == key || f.Path == key ||
                string.Equals(f.Spec.Name,key,StringComparison.OrdinalIgnoreCase);
            var matches = scope.Where(Match).ToArray();
            if (matches.Length == 0 && (_run == null || Graph.Category != WorkflowCategory.Exporter || key.Contains('/') || Guid.TryParse(key,out _)))
                matches = doc.Fields.Where(Match).ToArray();
            var suggested = key == "@active" ? active : matches.Length == 1 ? matches[0] : null;
            Inputs[key] = suggested != null && Accepts(key,suggested) ? suggested : null;
        }
    }

    public static object Parse(Type type,string text) => type.IsEnum ? Enum.Parse(type,text,true) :
        type == typeof(string) ? text : ValueConvert.Change(text,type)!;

    // Constrain menus where a Document Field directly feeds concrete typed ports.
    // Any and rank-polymorphic operators keep their full choice of inputs.
    public bool Accepts(string key, Field field)
    {
        foreach (var edge in Graph.Connections)
        {
            if (edge.SourceNode is not DocumentFieldNode node || node.GetValue<string>("field") != key) continue;
            if (!PlugField.TryShape(edge.Target.DataType,out var rank,out var element) || rank != 2 || element == null) continue;
            if (element == field.ElementType) continue;
            if (!field.Numeric || !(element.IsPrimitive && element != typeof(bool) && element != typeof(char))) return false;
        }
        return true;
    }

    private async Task<Dictionary<string,object?>> ExecuteAsync(Dictionary<object,Field> sources,CancellationToken token)
    {
        _doc.Idle();
        if (_revision != _doc.Revision) throw new InvalidOperationException("The document changed. Reopen the workflow.");
        var graph = Graph.Clone();
        var outputs = graph.Nodes.Where(n => n.Type is INamedOutputNodeType && n is not StandardInputStreamNode).ToArray();
        if (outputs.Length == 0) throw new InvalidOperationException("Add a named Output node.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        var needed = new HashSet<Node>();
        var copies = new Dictionary<Field,Array>();
        void Visit(Node node)
        {
            if (!needed.Add(node)) return;
            if (node is SaveFileNode or StreamSaveNode or SaveImageNode)
                throw new InvalidOperationException("Use a named file output and choose a destination in the export dialog.");
            if (node is DocumentFieldNode input)
            {
                var key = input.GetValue<string>("field");
                object? value = null;
                if (key == "@template")
                {
                    if (_run?.Template is { } bytes) value = new TerContent(bytes,(int)TerFileBase.Read(bytes).Version);
                }
                else if (Inputs.TryGetValue(key,out var field) && field != null)
                {
                    if (!Accepts(key,field)) throw new InvalidOperationException($"Incompatible input {field.Path} for {key}.");
                    if (!_doc.Fields.Contains(field)) throw new InvalidOperationException($"Unknown field for {key}.");
                    if (!copies.TryGetValue(field,out var copy)) copies[field] = copy = field.Snapshot();
                    sources[copy] = field;
                    value = copy;
                }
                else if (!Inputs.ContainsKey(key)) throw new InvalidOperationException($"Missing binding for '{key}'.");
                foreach (var pin in node.Inputs.OfType<InputPort>().Where(p => p.IsConnected).ToArray())
                {
                    if (pin.Name != "fallback") throw new InvalidOperationException("Bind Document Field keys with literals or globals.");
                    graph.Disconnect(pin);
                }
                input.Bind(value);
            }
            foreach (var port in node.Inputs.OfType<InputPort>())
                if (port.Upstream is { } upstream) Visit(upstream.Owner);
        }
        foreach (var output in outputs)
        {
            var name = output.GetValue<string>(((INamedOutputNodeType)output.Type).NameParameter);
            if (string.IsNullOrWhiteSpace(name) || !names.Add(name)) throw new InvalidDataException("Output names must be unique.");
            Visit(output);
        }
        foreach (var node in graph.Nodes.Where(n => !needed.Contains(n)).ToArray()) graph.RemoveNode(node);
        return await Task.Run(async () =>
        {
            var result = await WorkflowRunner.RunAsync(graph,cancellation:token);
            token.ThrowIfCancellationRequested();
            if (!result.Success) throw new InvalidOperationException(string.Join(Environment.NewLine,result.Errors));
            return names.ToDictionary(k => k,k => result.Outputs.GetValueOrDefault(k));
        },token).ConfigureAwait(false);
    }

    public async Task<(string Extension,byte[] Data)> ExportAsync(CancellationToken token = default)
    {
        var outputs = await ExecuteAsync(new(),token).ConfigureAwait(false);
        if (outputs.Count != 1) throw new InvalidDataException("Use one named image or file output.");
        return outputs.Values.Single() switch
        {
            ISavable file => (file.SuggestedExtension ?? "bin",file.ToBytes()),
            ImageMap8 image => ("png",ImageEncoders.Encode(image,ImageFormat.Png)),
            _ => throw new InvalidOperationException("Expected a named image or file output.")
        };
    }

    public async Task<DocumentRun> CreateAsync(string title,bool reference = false,CancellationToken token = default)
    {
        var sources = new Dictionary<object,Field>(ReferenceEqualityComparer.Instance);
        var outputs = await ExecuteAsync(sources,token);
        token.ThrowIfCancellationRequested();
        var basis = Graph.Category == WorkflowCategory.Importer ? null : sources.Values.FirstOrDefault() ?? _active;
        return Insert(_doc,title,outputs,basis,reference,sources,_revision,Graph);
    }

    internal static DocumentRun Insert(FieldDocument doc,string title,Dictionary<string,object?> outputs,Field? basis,
        bool reference,Dictionary<object,Field>? sources,long revision,Graph? graph = null)
    {
        var scalar = new List<Scalar>();
        var arrays = new Dictionary<string,object>();
        var template = outputs.GetValueOrDefault("template") as TerContent;
        var ter = template == null ? null : TerFileBase.Read(template.Bytes);
        foreach (var (key,value) in outputs)
        {
            if (value == null || value == template) continue;
            if (ter?.Version == 0 && key is "water" or "building" or "sloped" or "cliff" or "lava") continue;
            if (!PlugField.TryShape(value,out int rank,out _) || rank is not (0 or 2))
                throw new InvalidDataException($"Unsupported rank for {key}.");
            if (rank == 0) scalar.Add(Scalar.From(key,value));
            else arrays.Add(key,value);
        }
        if (scalar.Count + arrays.Count == 0) throw new InvalidOperationException("Workflow returned no fields or values.");
        var run = new DocumentRun(Guid.NewGuid(),doc.UniqueRun(string.IsNullOrWhiteSpace(title) ? "Results" : title.Trim()),
            scalar.ToArray(),template != null) { Template=template?.Bytes };
        using var edit = doc.Begin(run.Title,revision);
        edit.AddRun(run);
        var created = new Dictionary<string,Field>();
        foreach (var key in LiveRecipe.Order(graph,arrays.Keys))
        {
            var value = arrays[key];
            if (!reference && value is QuantizedGrid q && sources != null && sources.TryGetValue(q.Source,out var source))
            {
                created[key] = edit.Quantize(source,q.Levels,q.Minimum,q.Step,run,key);
                continue;
            }
            if (!reference && graph != null && LiveRecipe.Extract(graph,key,created,outputs) is { } recipe)
            {
                // Keep direct quantization in the compact native form. It also exposes inline
                // levels, minimum and step, even when the importer has no parameter pins.
                if (value is QuantizedGrid grid && recipe.Sources.Length == 1 && LiveRecipe.HasSimpleQuantizer(graph,key))
                {
                    var input = created.Single(pair=>pair.Value.Spec.Id==recipe.Sources[0]);
                    if (ReferenceEquals(arrays[input.Key],grid.Source))
                    {
                        created[key] = edit.Quantize(input.Value,grid.Levels,grid.Minimum,grid.Step,run,key);
                        continue;
                    }
                }
                created[key] = edit.Derive(recipe,run,key,value);
                continue;
            }
            var data = Samples.Copy(value);
            string group = run.Title;
            string semantic = key.StartsWith("height",StringComparison.OrdinalIgnoreCase) ? "core.elevation" : "core.field";
            double spacing = Convert.ToDouble(outputs.GetValueOrDefault("spacing") ?? (ter == null ? 1 : ter.Version < 4 ? 8 : 2));
            // Read the same invariant decimal shown in Values, avoiding a widened 0.10000000149.
            double granularity = run.Value("granularity") is { } units
                ? double.Parse(units,System.Globalization.CultureInfo.InvariantCulture) : ter?.Version < 4 ? 0.1 : 1;
            if (!(spacing > 0)) throw new InvalidDataException("Sample spacing must be positive.");
            var domain = new Domain("Samples",0,0,spacing,spacing,granularity);
            if (ter != null)
            {
                var description = TerrainProfile.Describe(ter,key,data,spacing,granularity);
                group += "/" + description.Group;
                domain = description.Domain;
                semantic = description.Semantic;
            }
            else if (basis != null)
            {
                var d = basis.Spec.Domain;
                double sx = (double)basis.Width/data.GetLength(1), sy = (double)basis.Height/data.GetLength(0);
                domain = d with { X=d.X+(sx-1)*d.Dx*.5,Z=d.Z+(sy-1)*d.Dz*.5,Dx=d.Dx*sx,Dz=d.Dz*sy };
                semantic = basis.Spec.Semantic;
            }
            created[key] = edit.AddOwned(group,key,data,domain,semantic,reference,ter == null ? null : key,run.Id);
        }
        edit.Commit();
        return run;
    }
}
