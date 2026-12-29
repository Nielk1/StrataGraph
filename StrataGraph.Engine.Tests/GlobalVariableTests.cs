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

    // -- The dynamic global-type list (the Value-node-registration pattern) ------

    [Fact]
    public void CanProvideEditor_AcceptsTheEditorSupportingTypes()
    {
        Assert.True(ValueNodeRegistration.CanProvideEditor(typeof(string)));
        Assert.True(ValueNodeRegistration.CanProvideEditor(typeof(bool)));
        Assert.True(ValueNodeRegistration.CanProvideEditor(typeof(int)));
        Assert.True(ValueNodeRegistration.CanProvideEditor(typeof(long)));
        Assert.True(ValueNodeRegistration.CanProvideEditor(typeof(float)));
        Assert.True(ValueNodeRegistration.CanProvideEditor(typeof(double)));
        Assert.True(ValueNodeRegistration.CanProvideEditor(typeof(decimal)));
        Assert.True(ValueNodeRegistration.CanProvideEditor(typeof(UVMode)));
    }

    [Fact]
    public void CanProvideEditor_RejectsNonEditorTypes()
    {
        // object ("Any") IS accepted: a boxed workflow's named outputs are Any-typed, and rejecting
        // them made the serializer drop every node whose input connected to an Any plug on load.
        Assert.True(ValueNodeRegistration.CanProvideEditor(typeof(object)));
        Assert.False(ValueNodeRegistration.CanProvideEditor(typeof(int[])));
        Assert.False(ValueNodeRegistration.CanProvideEditor(typeof(List<int>)));
        Assert.False(ValueNodeRegistration.CanProvideEditor(null));
    }

    [Fact]
    public void IdFor_StillMatchesCanProvideEditor()
    {
        // The two must never drift: every type IdFor names is editor-supporting, and vice versa.
        foreach (var type in new[] { typeof(string), typeof(bool), typeof(int), typeof(float), typeof(double), typeof(UVMode) })
        {
            Assert.NotNull(ValueNodeRegistration.IdFor(type));
            Assert.True(ValueNodeRegistration.CanProvideEditor(type));
        }
        // object ("Any") is editor-supporting (Any slots are text in the editor), so it gets an id
        // like every other editor-supporting type — but it is not one of the canonical named ids.
        Assert.NotNull(ValueNodeRegistration.IdFor(typeof(object)));
        Assert.True(ValueNodeRegistration.CanProvideEditor(typeof(object)));
    }

    [Fact]
    public void InputPlugTypes_ReturnsTheEditorSupportingInputTypesOfTheGraph()
    {
        var graph = new Graph();
        graph.AddNode(TestGraphs.PassNode("n1")); // int "in"
        var enumNode = new TestFunctionNodeType("test.enum",
            new[] { new PortSpec("mode", typeof(UVMode)) },
            new[] { new PortSpec("out", typeof(int)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal)));
        graph.AddNode(enumNode.Create());

        var types = graph.InputPlugTypes();
        Assert.Contains(typeof(int), types);
        Assert.Contains(typeof(UVMode), types);
        Assert.DoesNotContain(typeof(object), types); // Any-typed ports contribute nothing
    }

    [Fact]
    public void InputPlugTypes_FlattensArrayAndGenericPortTypes()
    {
        var graph = new Graph();
        var arrayNode = new TestFunctionNodeType("test.array",
            new[] { new PortSpec("grid", typeof(int[,])) },
            Array.Empty<PortSpec>(),
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal)));
        graph.AddNode(arrayNode.Create());

        var types = graph.InputPlugTypes();
        Assert.Contains(typeof(int[,]), types);
        Assert.Contains(typeof(int), types); // the array's element type is offered too
    }
}