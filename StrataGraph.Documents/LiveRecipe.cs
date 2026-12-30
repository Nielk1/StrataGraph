using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;

namespace StrataGraph.Documents;

/// <summary>The pure part of a graph between two named output boundaries. Inputs bind by persistent ID.</summary>
public sealed record LiveRecipe(string Workflow, Guid[] Sources)
{
    // Projects can be opened without the original importer. Never run file, stream, plugin or save
    // nodes from an embedded recipe, even when somebody has edited the project JSON by hand.
    private static readonly Lazy<NodeRegistry> Registry = new(() => new NodeRegistry(
        StandardNodes.Create().All.Where(t => t.Id.Split('.')[0] is
            "math" or "cast" or "compare" or "logic" or "null" or "value" or "extents" or
            "bool" or "split" or "compose" or "pack" or "flow" || t.Id is "field.quantize" or "document.field" or "meta.output")));

    private Graph Read()
    {
        var graph = WorkflowSerializer.Deserialize(Workflow,Registry.Value, issue => throw new InvalidDataException(issue));
        if (graph.Nodes.OfType<OutputNode>().Count() != 1 ||
            graph.Nodes.OfType<DocumentFieldNode>().Any(n => n.Inputs.OfType<InputPort>().Any(p => p.IsConnected)))
            throw new InvalidDataException("Invalid live field graph.");
        var inputs = graph.Nodes.OfType<DocumentFieldNode>().Select(n=>Guid.Parse(n.GetValue<string>("field")));
        if (Sources.Length == 0 || !inputs.ToHashSet().SetEquals(Sources))
            throw new InvalidDataException("Live field inputs do not match the saved dependencies.");
        return graph;
    }

    internal Scalar[] Parameters() => Read().Globals.Select(g=>Scalar.From(g.Name,g.Value!)).ToArray();

    internal LiveRecipe WithParameters(IReadOnlyDictionary<string,string> changes)
    {
        var graph = Read();
        foreach (var (key,text) in changes)
        {
            var g = graph.Globals.Single(g=>g.Name == key);
            g.Value = WorkflowPlan.Parse(g.DataType,text);
            if (g.Value is double d && !double.IsFinite(d) || g.Value is float f && !float.IsFinite(f))
                throw new ArgumentException($"Enter a finite value for {key}.");
        }
        return this with { Workflow=WorkflowSerializer.Serialize(graph) };
    }

    internal Array Evaluate(IReadOnlyList<Field> fields)
    {
        var graph = Read();
        var copies = fields.ToDictionary(f=>f.Spec.Id,f=>f.Snapshot());
        foreach (var input in graph.Nodes.OfType<DocumentFieldNode>())
            input.Bind(copies[Guid.Parse(input.GetValue<string>("field"))]);
        var result = Task.Run(()=>WorkflowRunner.RunAsync(graph)).GetAwaiter().GetResult();
        if (!result.Success) throw new InvalidOperationException(string.Join(Environment.NewLine,result.Errors));
        return Samples.Copy(result.Outputs.Values.Single() ?? throw new InvalidDataException("Live output is empty."));
    }

    // Topological ordering is independent of node layout and serialization order.
    internal static IEnumerable<string> Order(Graph? graph, IEnumerable<string> keys)
    {
        if (graph == null) return keys;
        var wanted = keys.ToHashSet(StringComparer.Ordinal);
        var visited = new HashSet<Node>();
        var order = new List<string>();
        void Visit(Node node)
        {
            if (!visited.Add(node)) return;
            foreach (var port in node.Inputs.OfType<InputPort>())
                if (port.Upstream is { } up) Visit(up.Owner);
            if (node is OutputNode && wanted.Remove(node.GetValue<string>("name")))
                order.Add(node.GetValue<string>("name"));
        }
        foreach (var output in graph.Nodes.OfType<OutputNode>()) Visit(output);
        return order.Concat(wanted);
    }

    internal static bool HasSimpleQuantizer(Graph graph,string key)
    {
        var output = graph.Nodes.OfType<OutputNode>().Single(n=>n.GetValue<string>("name")==key);
        var quantizer = output.Input<object>("value").Upstream?.Owner;
        return quantizer?.Type.Id=="field.quantize" &&
            quantizer.Inputs.OfType<InputPort>().All(p=>p.Name=="source" || !p.IsConnected);
    }

    internal static LiveRecipe? Extract(Graph graph, string key, IReadOnlyDictionary<string,Field> created,
        Dictionary<string,object?> outputs)
    {
        var end = graph.Nodes.OfType<OutputNode>().FirstOrDefault(n=>n.GetValue<string>("name")==key);
        if (end == null) return null;
        var keep = new HashSet<Node>();
        var boundaries = new Dictionary<Node,Field?>();
        string? scalarBoundary = null;
        void Visit(Node n)
        {
            if (n is OutputNode && n != end)
            {
                var name = n.GetValue<string>("name");
                if (created.TryGetValue(name,out var field)) boundaries[n]=field;
                else if (outputs.GetValueOrDefault(name)==null) boundaries[n]=null;
                else scalarBoundary = name;
                return;
            }
            if (!keep.Add(n)) return;
            foreach (var p in n.Inputs.OfType<InputPort>())
                if (p.Upstream != null && (n!=end || p.Name=="value")) Visit(p.Upstream.Owner);
        }
        Visit(end);
        if (!boundaries.Values.Any(f=>f!=null)) return null;
        if (scalarBoundary != null)
            throw new InvalidDataException($"Use a pinned global for '{scalarBoundary}' in the live calculation for '{key}'.");
        if (keep.Any(n=>!Registry.Value.Contains(n.Type.Id) || n is DocumentFieldNode))
            throw new InvalidDataException($"'{key}' mixes live outputs with unsupported nodes. Route each imported grid through its own named Output first.");
        var fragment = graph.Clone();
        fragment.Instructions = null; // Import instructions do not apply to a saved calculation.
        var kept = keep.Select(n=>n.Id).ToHashSet();
        foreach (var n in fragment.Nodes.Where(n=>!kept.Contains(n.Id)).ToList()) fragment.RemoveNode(n);
        foreach (var (node,field) in boundaries)
        {
            if (field == null) continue; // unconnected branch of a coalesce
            var replacement = fragment.AddNode(new DocumentFieldNodeType().Create());
            replacement.SetValue("field",field.Spec.Id.ToString());
            foreach (var edge in graph.Connections.Where(c=>c.SourceNode==node && keep.Contains(c.TargetNode)))
                fragment.Connect(replacement.Output<object>("value"),
                    fragment[edge.TargetNode.Id].Inputs.OfType<InputPort>().Single(p=>p.Name==edge.Target.Name));
        }
        // Presentation pins and their upstream nodes belong to the import, never the live calculation.
        foreach (var p in fragment[end.Id].Inputs.OfType<InputPort>().Where(p=>p.Name!="value"))
        {
            fragment.Disconnect(p);
            fragment[end.Id].SetValue(p.Name,p.Name=="name" ? key : "");
        }
        var pins = fragment.Nodes.SelectMany(n=>n.Inputs.Select(i=>n.GetRawValue(i.Name))).OfType<GlobalReference>()
            .Select(r=>r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        fragment.Globals.RemoveAll(g=>!pins.Contains(g.Name));
        if (fragment.Globals.Any(g=>g.Value==null || g.EffectiveEditor is FilePathEditor))
            throw new InvalidDataException("Live field parameters must be simple values.");
        return new(WorkflowSerializer.Serialize(fragment),boundaries.Values.OfType<Field>().Select(f=>f.Spec.Id).Distinct().ToArray());
    }
}
