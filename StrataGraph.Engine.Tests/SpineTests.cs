using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>The "spine" the future automation / sub-workflow / editor-UI work builds on:
/// editor-aware globals, a named output contract (OutputNode), a workflow registry, and the headless runner.</summary>
public class SpineTests
{
    [Fact]
    public void EditorSpec_RoundTrips()
    {
        var file = EditorSpec.From(new FilePathEditor { IsSave = true, IsDirectory = false, Filter = "TER files (*.ter)|*.ter" });
        Assert.Equal(EditorSpec.FilePath, file.Kind);
        Assert.True(file.IsSave);
        Assert.Equal("TER files (*.ter)|*.ter", file.Filter);
        var editor = file.ToEditor();
        var restored = Assert.IsType<FilePathEditor>(editor);
        Assert.True(restored.IsSave);
        Assert.Equal("TER files (*.ter)|*.ter", restored.Filter);

        Assert.Equal(EditorSpec.Enum, EditorSpec.From(new EnumEditor()).Kind);
        Assert.IsType<EnumEditor>(EditorSpec.From(new EnumEditor()).ToEditor());
        Assert.Null(EditorSpec.From(null));
    }

    [Fact]
    public void Global_EnumWithEditor_RoundTrips_AndResolvesByReflection()
    {
        // UVMode is an enum that is NOT in the serializer's KnownTypes table, so this also proves the
        // reflection type-resolution fallback (and the editor descriptor) both survive a round-trip.
        var graph = new Graph { Name = "globals" };
        graph.Globals.Add(new GlobalVariable
        {
            Name = "mode",
            DataType = typeof(UVMode),
            Value = UVMode.Triplanar,
            Editor = new EnumEditor(),
        });

        var restored = WorkflowSerializer.Deserialize(WorkflowSerializer.Serialize(graph), StandardNodes.Create());

        var g = restored.Globals[0];
        Assert.Equal(typeof(UVMode), g.DataType);
        Assert.Equal(UVMode.Triplanar, g.Value);
        Assert.IsType<EnumEditor>(g.Editor);
        Assert.IsType<EnumEditor>(g.EffectiveEditor);
    }

    [Fact]
    public void RoundTrip_PreservesOutputNode()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph { Name = "outputs" };
        var value = graph.AddNode(registry["value.int"].Create());
        value.SetValue("value", 5);
        var output = graph.AddNode(registry["meta.output"].Create());
        output.SetValue("name", "result");
        graph.Connect(value.Output<int>("value"), output.Input<object>("value"));

        var restored = WorkflowSerializer.Deserialize(WorkflowSerializer.Serialize(graph), StandardNodes.Create());

        var rOutput = restored[output.Id];
        Assert.Equal("meta.output", rOutput.Type.Id);
        Assert.Equal("result", rOutput.GetValue<string>("name"));
        Assert.Single(restored.Connections);
    }

    [Fact]
    public void Graph_Clone_IsDeepAndIndependent()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph { Name = "clone" };
        graph.Globals.Add(new GlobalVariable { Name = "x", DataType = typeof(string), Value = "hello" });
        var value = graph.AddNode(registry["value.int"].Create());
        value.SetValue("value", 7);
        var coalesce = graph.AddNode(registry["null.coalesce"].Create());
        graph.Connect(value.Output<int>("value"), coalesce.Input<object>("value"));
        var valueId = value.Id;

        var clone = graph.Clone();

        Assert.Equal("clone", clone.Name);
        Assert.Equal(2, clone.Nodes.Count);
        Assert.Equal(1, clone.Connections.Count);
        Assert.Equal(7, clone[valueId].GetValue<int>("value"));
        Assert.Same(clone, clone[valueId].Graph);            // clone's node belongs to the clone
        Assert.Same(graph, value.Graph);                     // original node still belongs to the original
        Assert.NotSame(value, clone[valueId]);               // and it is a different instance

        // Mutating the clone must not leak back into the source graph.
        clone[valueId].SetValue("value", 99);
        Assert.Equal(7, graph[valueId].GetValue<int>("value"));
    }

    [Fact]
    public async Task Runner_ReturnsNamedOutputs()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph { Name = "run" };
        var value = graph.AddNode(registry["value.float"].Create());
        value.SetValue("value", 3.0f);
        var output = graph.AddNode(registry["meta.output"].Create());
        output.SetValue("name", "answer");
        graph.Connect(value.Output<float>("value"), output.Input<object>("value"));

        var result = await WorkflowRunner.RunAsync(graph);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(2, result.TotalNodes);
        Assert.Equal(2, result.RanNodes);
        Assert.Equal(3.0f, (float)result.Outputs["answer"]!);
    }

    [Fact]
    public async Task Runner_BindsInputsToGlobals()
    {
        var graph = new Graph { Name = "bind" };
        graph.Globals.Add(new GlobalVariable { Name = "in", DataType = typeof(int), Value = 0 });
        graph.Globals.Add(new GlobalVariable { Name = "mode", DataType = typeof(UVMode) });

        var result = await WorkflowRunner.RunAsync(graph, new Dictionary<string, object?>
        {
            ["in"] = "42",
            ["mode"] = "WallLock",
        });

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(42, graph.Globals.First(g => g.Name == "in").Value);
        Assert.Equal(UVMode.WallLock, graph.Globals.First(g => g.Name == "mode").Value);
    }

    [Fact]
    public async Task Runner_ReportsUnknownInputs()
    {
        var graph = new Graph { Name = "unknown" };
        var result = await WorkflowRunner.RunAsync(graph, new Dictionary<string, object?> { ["nope"] = 1 });
        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("nope"));
    }

    [Fact]
    public void Registry_AddGetContains()
    {
        var registry = new WorkflowRegistry();
        registry.Add(new WorkflowEntry("a", "A", "desc", () => new Graph { Name = "a" }));
        Assert.True(registry.Contains("a"));
        Assert.Equal("A", registry["a"].Name);
        Assert.Equal("a", registry["a"].Create().Name);
        Assert.Throws<UnknownWorkflowException>(() => registry.Get("zzz"));
        Assert.Throws<ArgumentException>(() => registry.Add(new WorkflowEntry("a", "dup", null, () => new Graph())));
    }

    [Fact]
    public void Registry_DetectsReferenceCycles()
    {
        Graph Make(string referenced = "")
        {
            var g = new Graph();
            g.AddNode(new RefNodeType(referenced).Create());
            return g;
        }

        var cyclic = new WorkflowRegistry();
        cyclic.Add(new WorkflowEntry("a", "A", null, () => Make("b")));
        cyclic.Add(new WorkflowEntry("b", "B", null, () => Make("a")));
        Assert.True(cyclic.HasCycle("a"));
        Assert.True(cyclic.HasCycle("b"));

        var self = new WorkflowRegistry();
        self.Add(new WorkflowEntry("s", "S", null, () => Make("s")));
        Assert.True(self.HasCycle("s"));

        var acyclic = new WorkflowRegistry();
        acyclic.Add(new WorkflowEntry("x", "X", null, () => Make("y")));
        acyclic.Add(new WorkflowEntry("y", "Y", null, () => Make()));
        Assert.False(acyclic.HasCycle("x"));
        Assert.False(acyclic.HasCycle("y"));
    }
}

/// <summary>A test node whose type references another workflow by id (drives the registry's cycle check).</summary>
public sealed class RefNode : Node
{
    internal RefNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?>(StringComparer.Ordinal));
}

public sealed class RefNodeType : NodeType, IWorkflowReference
{
    private readonly string _referenced;

    public RefNodeType(string referenced) : base("test.ref") { _referenced = referenced; }

    public string ReferencedWorkflowId => _referenced;
    public override string Name => "Ref";
    public override Node Create() => new RefNode(this);
}