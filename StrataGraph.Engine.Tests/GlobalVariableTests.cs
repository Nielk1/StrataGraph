using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The global-variable lifecycle: adding (with the duplicate-name guard), renaming (which must
/// re-point every <see cref="GlobalReference"/> pin — the engine resolves pins by an ordinal name
/// comparison, so a rename that skipped this step would leave every pin dangling), retyping (which
/// coerces the value and resets the editor), and detaching.
/// </summary>
public class GlobalVariableTests
{
    private static (Graph graph, Node node) StringGraph()
    {
        var graph = new Graph { Name = "globals" };
        var node = graph.AddNode(TestGraphs.PassNode("n1"));
        return (graph, node);
    }

    [Fact]
    public void AddGlobal_DuplicateName_Throws()
    {
        var graph = new Graph();
        graph.AddGlobal(new GlobalVariable { Name = "input", DataType = typeof(string) });
        var duplicate = new GlobalVariable { Name = "input", DataType = typeof(string) };
        Assert.Throws<DuplicateGlobalNameException>(() => graph.AddGlobal(duplicate));
        Assert.Single(graph.Globals);
    }

    [Fact]
    public void AddGlobal_AutoName_AssignsUniqueNames()
    {
        var graph = new Graph();
        var first = graph.AddGlobal(new GlobalVariable { DataType = typeof(string) });
        var second = graph.AddGlobal(new GlobalVariable { DataType = typeof(string) });
        Assert.Equal("global_1", first.Name);
        Assert.Equal("global_2", second.Name);
    }

    [Fact]
    public void AddGlobal_AutoName_AvoidsExistingNames()
    {
        var graph = new Graph();
        graph.AddGlobal(new GlobalVariable { Name = "global_1", DataType = typeof(string) });
        var auto = graph.AddGlobal(new GlobalVariable { DataType = typeof(string) });
        Assert.Equal("global_2", auto.Name);
    }

    [Fact]
    public void RenameGlobal_RePointsEveryPinnedSlot()
    {
        var (graph, node) = StringGraph();
        graph.AddGlobal(new GlobalVariable { Name = "old", DataType = typeof(string), Value = "7" });
        node.SetPin("in", "old");

        graph.RenameGlobal("old", "new");

        Assert.Equal("new", graph.Globals[0].Name);
        // The pin is re-pointed, not orphaned: reading the slot resolves through the graph.
        Assert.Equal("new", Assert.IsType<GlobalReference>(node.GetRawValue("in")).Name);
        Assert.Equal(7, node.GetValue<int>("in")); // the int slot converts the string global's value
        Assert.Equal("7", graph.Globals[0].Value);
    }

    [Fact]
    public void RenameGlobal_DuplicateName_Throws_AndLeavesTheGraphUnchanged()
    {
        var (graph, node) = StringGraph();
        graph.AddGlobal(new GlobalVariable { Name = "a", DataType = typeof(string) });
        graph.AddGlobal(new GlobalVariable { Name = "b", DataType = typeof(string) });
        node.SetPin("in", "a");

        Assert.Throws<DuplicateGlobalNameException>(() => graph.RenameGlobal("a", "b"));

        Assert.Equal("a", graph.Globals[0].Name);
        Assert.Equal("a", Assert.IsType<GlobalReference>(node.GetRawValue("in")).Name);
    }

    [Fact]
    public void RenameGlobal_ThroughTheVariableProperty_RoutesThroughTheGraph()
    {
        var (graph, node) = StringGraph();
        var variable = graph.AddGlobal(new GlobalVariable { Name = "old", DataType = typeof(string) });
        node.SetPin("in", "old");

        variable.Name = "renamed";

        Assert.Equal("renamed", graph.Globals[0].Name);
        Assert.Equal("renamed", Assert.IsType<GlobalReference>(node.GetRawValue("in")).Name);
    }

    [Fact]
    public void Retype_CoercesTheValue_AndResetsTheEditor()
    {
        var graph = new Graph();
        var variable = graph.AddGlobal(new GlobalVariable { Name = "g", DataType = typeof(string), Value = "7" });

        variable.DataType = typeof(int);

        Assert.Equal(7, variable.Value);
        Assert.IsType<NumberEditor>(variable.Editor);

        variable.DataType = typeof(UVMode); // 7 converts to the enum's backing numeric value
        Assert.Equal((UVMode)7, variable.Value);
        Assert.IsType<EnumEditor>(variable.Editor);
    }

    [Fact]
    public void Retype_PinnedSlotsKeepWorking_TheirOwnTypeConvertsOnRead()
    {
        var (graph, node) = StringGraph();
        graph.AddGlobal(new GlobalVariable { Name = "g", DataType = typeof(string), Value = "42" });
        node.SetPin("in", "g"); // the slot is an int — it converts the global's value when it reads it

        graph.Globals[0].DataType = typeof(int);

        Assert.Equal(42, node.GetValue<int>("in"));
        Assert.Equal(42, graph.Globals[0].Value);
    }

    [Fact]
    public void RemovedGlobal_Detaches_ItsVariable()
    {
        var graph = new Graph();
        var variable = graph.AddGlobal(new GlobalVariable { Name = "g", DataType = typeof(string) });
        Assert.Same(graph, variable.Owner);

        // The editor's RemoveGlobal unbinds any pins, detaches the variable, then drops it from the list.
        variable.Owner = null;
        graph.Globals.Remove(variable);

        // A detached variable no longer routes edits through a graph: renaming it is a plain store.
        variable.Name = "detached";
        Assert.Equal("detached", variable.Name);
        Assert.Empty(graph.Globals);
    }
}