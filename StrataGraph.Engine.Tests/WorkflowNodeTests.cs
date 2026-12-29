using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The Workflow Node: a registered workflow boxed as a reusable node whose typed input pins are the
/// workflow's globals and whose typed output plugs are the workflow's named outputs. Covers port
/// materialization, evaluation (pins resolving from the parent graph's globals), cycle blocking, and
/// round-trip serialization.
/// </summary>
public class WorkflowNodeTests
{
    private static NodeRegistry Registry => StandardNodes.Create();

    /// <summary>Builds a boxed workflow: a global "in" (int) feeding a named output "result".</summary>
    private static Graph MakeBoxedWorkflow(string outputName = "result")
    {
        var registry = Registry;
        var graph = new Graph { Name = "boxed" };
        graph.AddGlobal(new GlobalVariable { Name = "in", DataType = typeof(int), Value = 0 });
        var value = graph.AddNode(registry["value.int32"].Create());
        value.SetPin("value", "in");
        var output = graph.AddNode(registry["meta.output"].Create());
        output.SetValue("name", outputName);
        graph.Connect(value.Output<int>("value"), output.Input<object>("value"));
        return graph;
    }

    /// <summary>A template whose graph factory re-loads the boxed workflow from a captured source graph.</summary>
    private static WorkflowNodeTemplate MakeTemplate(string id, Graph source, IReadOnlyList<PortSpec>? inputs = null, IReadOnlyList<PortSpec>? outputs = null)
    {
        var template = new WorkflowNodeTemplate(id, id, null,
            inputs ?? source.Globals.Select(g => new PortSpec(g.Name, g.DataType, g.Value, g.Editor, null)).ToList(),
            outputs ?? new[] { PortSpec.Any("result", null) });
        template.Template = () => source.Clone();
        return template;
    }

    [Fact]
    public void NodeType_MaterializesPortsFromTemplate()
    {
        var source = MakeBoxedWorkflow();
        source.AddGlobal(new GlobalVariable { Name = "scale", DataType = typeof(double), Value = 1.0 });
        var template = MakeTemplate("wf", source,
            inputs: new[]
            {
                new PortSpec("in", typeof(int), 0, null, null),
                new PortSpec("scale", typeof(double), 1.0, null, null),
            },
            outputs: new[] { PortSpec.Any("result", null) });

        var type = new WorkflowNodeType(template);
        var node = type.Create();

        Assert.Equal("wf", type.Id);
        Assert.Equal("wf", type.ReferencedWorkflowId);
        Assert.Equal(new[] { "in", "scale" }, node.Inputs.Select(p => p.Name));
        Assert.Equal(new[] { "result" }, node.Outputs.Select(p => p.Name));
        Assert.IsType<WorkflowNode>(node);
    }

    [Fact]
    public async Task Compute_ResolvesPinsFromParentGlobals_AndExposesNamedOutputs()
    {
        var source = MakeBoxedWorkflow("result");
        var template = MakeTemplate("wf", source);
        var type = new WorkflowNodeType(template);

        var graph = new Graph { Name = "parent" };
        graph.AddGlobal(new GlobalVariable { Name = "in", DataType = typeof(int), Value = 42 });
        var node = (WorkflowNode)graph.AddNode(type.Create());
        node.SetPin("in", "in");

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);

        Assert.Equal(42, evaluator.TryGetOutput(node, "result"));
    }

    [Fact]
    public async Task Compute_FailsWhenPinnedGlobalIsMissing()
    {
        var source = MakeBoxedWorkflow("result");
        var template = MakeTemplate("wf", source);
        var type = new WorkflowNodeType(template);

        var graph = new Graph { Name = "parent" };
        // No global "in": the node's pin to it must fail rather than silently pass null.
        var node = (WorkflowNode)graph.AddNode(type.Create());
        node.SetPin("in", "in");

        var evaluator = new GraphEvaluator(graph);
        await Assert.ThrowsAsync<MissingGlobalVariableException>(() => evaluator.PullNodeAsync(node).AsTask());
    }

    [Fact]
    public void TemplateRegistry_DetectsDirectSelfReference()
    {
        // A boxed workflow whose own node boxes itself: boxing it into a graph must be rejected.
        var templates = new WorkflowNodeTemplateRegistry();
        var selfTemplate = MakeTemplate("self", MakeBoxedWorkflow());
        templates.Add(selfTemplate);
        // The boxed workflow's node references the workflow itself (self -> self).
        selfTemplate.Template = () =>
        {
            var g = MakeBoxedWorkflow();
            g.AddNode(new WorkflowNodeType(selfTemplate).Create());
            return g;
        };

        var graph = new Graph { Name = "parent" };
        Assert.True(templates.HasCycle("self", graph));
    }

    [Fact]
    public void TemplateRegistry_DetectsTransitiveCycle()
    {
        // a's node boxes b, and b's node boxes a: boxing either into a graph that already holds the
        // other would close a cycle.
        var templates = new WorkflowNodeTemplateRegistry();
        var aSource = MakeBoxedWorkflow("aout");
        var bSource = MakeBoxedWorkflow("bout");

        var aTemplate = MakeTemplate("a", aSource);
        var bTemplate = MakeTemplate("b", bSource);
        templates.Add(aTemplate);
        templates.Add(bTemplate);

        // Make each template's boxed node reference the other by planting a workflow-node in the source graph.
        aTemplate.Template = () =>
        {
            var g = aSource.Clone();
            g.AddNode(new WorkflowNodeType(bTemplate).Create());
            return g;
        };
        bTemplate.Template = () =>
        {
            var g = bSource.Clone();
            g.AddNode(new WorkflowNodeType(aTemplate).Create());
            return g;
        };

        // A graph that already contains a boxed "a" node: boxing "b" into it closes the cycle a -> b -> a.
        var graph = new Graph { Name = "parent" };
        graph.AddNode(new WorkflowNodeType(aTemplate).Create());

        Assert.True(templates.HasCycle("b", graph));
    }

    [Fact]
    public void TemplateRegistry_AllowsAcyclicReference()
    {
        // a boxes b (a one-way reference): no cycle, so it must be allowed.
        var templates = new WorkflowNodeTemplateRegistry();
        var aTemplate = MakeTemplate("a", MakeBoxedWorkflow("aout"));
        var bTemplate = MakeTemplate("b", MakeBoxedWorkflow("bout"));
        templates.Add(aTemplate);
        templates.Add(bTemplate);

        aTemplate.Template = () =>
        {
            var g = MakeBoxedWorkflow("aout");
            g.AddNode(new WorkflowNodeType(bTemplate).Create());
            return g;
        };

        var graph = new Graph { Name = "parent" };
        Assert.False(templates.HasCycle("a", graph));
    }

    [Fact]
    public void RoundTrip_PreservesWorkflowNodeShape()
    {
        // The boxed workflow's shape (its globals and named outputs) must survive a serialize/deserialize
        // cycle through the ResolveNode hook, so a saved graph reopens with the same node ports.
        var source = MakeBoxedWorkflow("result");
        var template = MakeTemplate("wf", source);
        var type = new WorkflowNodeType(template);

        var graph = new Graph { Name = "parent" };
        graph.AddGlobal(new GlobalVariable { Name = "in", DataType = typeof(int), Value = 7 });
        var node = graph.AddNode(type.Create());
        node.SetPin("in", "in");

        var json = WorkflowSerializer.Serialize(graph);
        var restored = WorkflowSerializer.Deserialize(json, Registry,
            resolveNode: typeId => typeId == "wf" ? new WorkflowNodeType(template).Create() : null);

        var rNode = restored[node.Id];
        Assert.IsType<WorkflowNode>(rNode);
        Assert.Equal(new[] { "in" }, rNode.Inputs.Select(p => p.Name));
        Assert.Equal(new[] { "result" }, rNode.Outputs.Select(p => p.Name));
        Assert.IsType<GlobalReference>(rNode.GetRawValue("in"));
    }

    [Fact]
    public void Deserialize_WithoutResolveHook_SkipsWorkflowNode()
    {
        // Without the hook, a workflow-node's per-instance type is unknown to the registry and is skipped
        // (reported), preserving the pre-workflow-node behaviour.
        var source = MakeBoxedWorkflow("result");
        var template = MakeTemplate("wf", source);
        var type = new WorkflowNodeType(template);

        var graph = new Graph { Name = "parent" };
        graph.AddNode(type.Create());

        var issues = new List<string>();
        var restored = WorkflowSerializer.Deserialize(WorkflowSerializer.Serialize(graph), Registry, issues.Add);

        Assert.Empty(restored.Nodes);
        Assert.Contains(issues, i => i.Contains("wf"));
    }

    [Fact]
    public void RoundTrip_AnyTypedOutputConnection_SurvivesLoad()
    {
        // The boxed-workflow bug: a boxed workflow's named outputs are Any-typed (typeof(object)).
        // When a parent graph's node input connects to such a plug, the stored port name resolved to
        // null on load (CanProvideEditor rejected object), the port lookup failed, and the connection
        // — and the whole downstream node — silently disappeared. Any must round-trip.
        var source = MakeBoxedWorkflow("result");
        var template = MakeTemplate("wf", source);
        var wfType = new WorkflowNodeType(template);

        var registry = Registry;
        var graph = new Graph { Name = "parent" };
        var wfNode = graph.AddNode(wfType.Create());

        // A node whose input is wired to the boxed workflow's Any-typed output plug.
        var coalesce = graph.AddNode(registry["null.coalesce"].Create());
        graph.Connect(wfNode.Output<object>("result"), coalesce.Input<object>("value"));

        var issues = new List<string>();
        var restored = WorkflowSerializer.Deserialize(WorkflowSerializer.Serialize(graph), registry, issues.Add,
            resolveNode: typeId => typeId == "wf" ? new WorkflowNodeType(template).Create() : null);

        Assert.Empty(issues);
        Assert.Equal(2, restored.Nodes.Count);
        var rCoalesce = restored[coalesce.Id];
        Assert.Equal("null.coalesce", rCoalesce.Type.Id);
        Assert.True(rCoalesce.Inputs[0].IsAny);
        // The connection to the Any-typed plug must survive, not be dropped as unresolved.
        var connection = Assert.Single(restored.Connections);
        Assert.Equal("result", connection.Source.Name);
        Assert.True(connection.Source.IsAny);
    }

    [Fact]
    public void RoundTrip_AnyTypedGlobal_RoundTrips()
    {
        // A global of the Any type (object) must also round-trip: the serializer stored its type as
        // "Any" (TypeDisplay maps object → "Any"), which the KnownTypes table must resolve back.
        var graph = new Graph { Name = "any-global" };
        graph.AddGlobal(new GlobalVariable { Name = "anything", DataType = typeof(object), Value = "hello" });

        var json = WorkflowSerializer.Serialize(graph);
        var restored = WorkflowSerializer.Deserialize(json, Registry);

        var global = Assert.Single(restored.Globals);
        Assert.Equal("anything", global.Name);
        Assert.Equal(typeof(object), global.DataType);
        Assert.Equal("hello", global.Value as string);
    }
}