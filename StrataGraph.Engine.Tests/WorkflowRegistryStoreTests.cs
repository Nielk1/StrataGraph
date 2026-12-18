using StrataGraph.Engine.Core;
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

    private static Graph MakeGraph(string name)
    {
        var registry = StandardNodes.Create();
        var graph = new Graph { Name = name };
        var value = graph.AddNode(registry["value.int"].Create());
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
        Assert.Equal(2, loaded!.Nodes.Count);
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
}