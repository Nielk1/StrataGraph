using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The Workflow Registry: a general, name-keyed location where saved workflows are pooled so later
/// tools (the CLI runner) can reference them by name instead of a full filepath.
/// </summary>
public class WorkflowRegistryStoreTests : IDisposable
{
    private readonly string _directory;

    public WorkflowRegistryStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "stragraph-registry-tests", Guid.NewGuid().ToString("N"));
        WorkflowRegistryStore.UseRegistryDirectoryForTests(_directory);
    }

    public void Dispose()
    {
        WorkflowRegistryStore.UseRegistryDirectoryForTests(null);
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { /* best effort */ }
    }

    [Fact]
    public void FileEditorPropagatesThroughABoxAndItsParentOnReload()
    {
        var registry = TestGraphs.FilePickers();
        var child = new Graph();
        child.AddGlobal(new GlobalVariable { Name = "path", Value = "input.txt" });
        child.AddNode(registry["test.txt"].Create()).SetPin("path", "path");
        WorkflowRegistryStore.Save("child", child);

        var outer = new Graph();
        outer.AddGlobal(new GlobalVariable { Name = "input", Value = "map.txt", Editor = new TextEditor() });
        var box = WorkflowRegistryStore.Box(WorkflowRegistryStore.List().Single(), registry);
        outer.AddNode(box.Create()).SetPin("path", "input");
        WorkflowRegistryStore.Save("outer", outer);

        var loaded = WorkflowRegistryStore.Load("outer", TestGraphs.FilePickers())!;
        var actual = Assert.IsType<FilePathEditor>(loaded.Globals.Single().EffectiveEditor);
        Assert.Equal(Assert.IsType<FilePathEditor>(child.Globals.Single().EffectiveEditor).Filter, actual.Filter);
        Assert.Contains("*.txt", actual.DialogFilter);
        Assert.Equal("map.txt", loaded.Nodes.Single().GetValue("path"));
    }

    private static Graph MakeGraph(string name)
    {
        var registry = StandardNodes.Create();
        var graph = new Graph { Name = name };
        var value = graph.AddNode(registry["value.int32"].Create());
        value.SetValue("value", 7);
        var coalesce = graph.AddNode(registry["null.coalesce"].Create());
        graph.Connect(value.Output<int>("value"), coalesce.Input<object>("value"));
        return graph;
    }

    [Fact]
    public void Save_Load_RoundTrips()
    {
        WorkflowRegistryStore.Save("my workflow", MakeGraph("my workflow"));

        var loaded = WorkflowRegistryStore.Load("my workflow", StandardNodes.Create());

        Assert.NotNull(loaded);
        Assert.Single(loaded.Connections);
    }

    [Fact]
    public void Load_UnknownName_ReturnsNull()
    {
        Assert.Null(WorkflowRegistryStore.Load("does not exist", StandardNodes.Create()));
    }

    [Fact]
    public void List_FindsSavedWorkflows_WithDescriptions()
    {
        WorkflowRegistryStore.Save("alpha", MakeGraph("alpha"), "first one");
        WorkflowRegistryStore.Save("beta", MakeGraph("beta"));

        var listed = WorkflowRegistryStore.List();

        Assert.Equal(new[] { "alpha", "beta" }, listed.Select(w => w.Name));
        Assert.Equal("first one", listed[0].Description);
        Assert.True(listed[0].HasDescription);
        Assert.False(listed[1].HasDescription);
    }

    [Fact]
    public void Save_Twice_ReplacesInPlace()
    {
        WorkflowRegistryStore.Save("dup", MakeGraph("dup"));
        WorkflowRegistryStore.Save("dup", MakeGraph("dup"));

        var listed = WorkflowRegistryStore.List();
        Assert.Single(listed);
        var loaded = WorkflowRegistryStore.Load("dup", StandardNodes.Create());
        Assert.NotNull(loaded);
    }

    [Fact]
    public void Delete_RemovesEntry()
    {
        WorkflowRegistryStore.Save("gone", MakeGraph("gone"));
        Assert.True(WorkflowRegistryStore.Delete("gone"));
        Assert.Empty(WorkflowRegistryStore.List());
        Assert.False(WorkflowRegistryStore.Delete("gone"));   // already gone
    }

    [Fact]
    public void KeyFor_SanitizesInvalidFileNameChars()
    {
        var key = WorkflowRegistryStore.KeyFor("bad:name*?");
        Assert.NotNull(key);
        Assert.DoesNotContain(":", key);
        Assert.DoesNotContain("*", key);
        Assert.DoesNotContain("?", key);
        Assert.Null(WorkflowRegistryStore.KeyFor("   "));
    }

    private static Graph Child()
    {
        var graph = new Graph { Name = "Display name differs from registry key" };
        graph.AddGlobal(new GlobalVariable { Name = "amount", DataType = typeof(int), Value = 3 });
        var value = graph.AddNode(StandardNodes.Create()["value.int32"].Create());
        value.SetPin("value", "amount");
        var output = graph.AddNode(new OutputNodeType().Create());
        output.SetValue("name", "result");
        graph.Connect(value.Output<int>("value"), output.Input<object>("value"));
        return graph;
    }

    [Fact]
    public void BoxUsesInputGuidanceWithoutAddingPortsOrChangingRegistrySummary()
    {
        var child = Child();
        child.Instructions = "Set the amount before running.";
        child.Globals.Single().Description = "Amount to add.";
        WorkflowRegistryStore.Save("child", child, "Registry summary");

        var box = WorkflowRegistryStore.Box(Assert.Single(WorkflowRegistryStore.List()), StandardNodes.Create());
        Assert.Equal("Registry summary", box.Description);
        var input = Assert.Single(box.Inputs);
        Assert.Equal("amount", input.Name);
        Assert.Equal("Amount to add.", input.Description);
        Assert.Equal(typeof(int), input.DataType);
    }

    private static Graph Parent(string key)
    {
        var graph = new Graph { Name = "Parent" };
        graph.AddGlobal(new GlobalVariable { Name = "amount", DataType = typeof(int), Value = 42 });
        var template = new WorkflowNodeTemplate(key, key, null,
            [new PortSpec("amount", typeof(int))], [PortSpec.Any("result")]);
        var box = graph.AddNode(new WorkflowNodeType(template).Create());
        box.SetPin("amount", "amount");
        box.CustomName = "My instance";
        var output = graph.AddNode(new OutputNodeType().Create());
        output.SetValue("name", "result");
        graph.Connect(box.Output<object>("result"), output.Input<object>("value"));
        return graph;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BoxedWorkflow_ReopensWithFreshRegistryAndRuns(bool fromRegistry)
    {
        WorkflowRegistryStore.Save("Child workflow", Child(), "Registered child");
        var parent = Parent("Child workflow");
        var path = Path.Combine(_directory, "standalone.json");
        if (fromRegistry) WorkflowRegistryStore.Save("Parent", parent);
        else WorkflowSerializer.Save(parent, path);

        // No custom hook or warm template cache, just the two load paths used by the hosts.
        var issues = new List<string>();
        var loaded = fromRegistry
            ? WorkflowRegistryStore.Load("Parent", StandardNodes.Create(), issues.Add)!
            : WorkflowSerializer.Load(path, StandardNodes.Create(), issues.Add);
        Assert.Empty(issues);
        var box = Assert.IsType<WorkflowNode>(loaded[parent.Nodes[0].Id]);
        Assert.Equal("My instance", box.CustomName);
        Assert.Equal("Registered child", box.Type.Description);
        Assert.Equal("amount", Assert.IsType<GlobalReference>(box.GetRawValue("amount")).Name);
        Assert.Same(box.Output<object>("result"), Assert.Single(loaded.Connections).Source);
        var run = await WorkflowRunner.RunAsync(loaded);
        Assert.True(run.Success, string.Join(", ", run.Errors));
        Assert.Equal(42, run.Outputs["result"]);
    }

    [Fact]
    public async Task NestedBoxes_KeepIndependentInlineAndWiredInputs()
    {
        WorkflowRegistryStore.Save("Leaf", Child());
        WorkflowRegistryStore.Save("Middle", Parent("Leaf"));
        var entry = WorkflowRegistryStore.List().Single(w => w.Key == "Middle");
        var registry = StandardNodes.Create();
        var type = WorkflowRegistryStore.Box(entry, registry);
        var graph = new Graph();
        var literal = graph.AddNode(type.Create());
        literal.SetValue("amount", 17);
        var wired = graph.AddNode(type.Create());
        var value = graph.AddNode(registry["value.int32"].Create());
        value.SetValue("value", 29);
        graph.Connect(value.Output<int>("value"), wired.Input<int>("amount"));
        WorkflowRegistryStore.Save("Outer", graph);

        var restored = WorkflowRegistryStore.Load("Outer", StandardNodes.Create())!;
        var evaluator = new GraphEvaluator(restored);
        var run = await WorkflowRunner.RunAsync(restored, evaluator);
        Assert.True(run.Success, string.Join(", ", run.Errors));
        Assert.Equal(17, evaluator.TryGetOutput(restored[literal.Id], "result"));
        Assert.Equal(29, evaluator.TryGetOutput(restored[wired.Id], "result"));
    }

    [Fact]
    public void BoxKeyCanMatchBuiltInTypeWithoutReplacingOrdinaryNodes()
    {
        WorkflowRegistryStore.Save("value.int32", Child());
        var graph = Parent("value.int32");
        var standard = graph.AddNode(StandardNodes.Create()["value.int32"].Create());
        WorkflowRegistryStore.Save("Parent", graph);
        var loaded = WorkflowRegistryStore.Load("Parent", StandardNodes.Create())!;
        Assert.IsType<WorkflowNode>(loaded[graph.Nodes[0].Id]);
        Assert.IsType<ValueNode>(loaded[standard.Id]);
    }

    [Fact]
    public void MissingOrCyclicDependencyCannotProduceAPartialGraph()
    {
        WorkflowRegistryStore.Save("Outer", Parent("Missing"));
        var registry = StandardNodes.Create();
        var error = Assert.Throws<InvalidWorkflowException>(() => WorkflowRegistryStore.Load("Outer", registry));
        Assert.Contains("Missing", error.Message);

        WorkflowRegistryStore.Save("Missing", Parent("Outer"));
        var cycle = Assert.Throws<InvalidWorkflowException>(() => WorkflowRegistryStore.Load("Outer", registry));
        Assert.Contains("cycle", cycle.Message);
        WorkflowRegistryStore.Save("Missing", Child());
        Assert.IsType<WorkflowNode>(WorkflowRegistryStore.Load("Outer", registry)!.Nodes[0]);
    }
}