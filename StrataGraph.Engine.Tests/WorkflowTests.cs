using System.Drawing;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Engine.Tests;

public class WorkflowTests
{
    [Fact]
    public void GuidanceSurvivesRenameReorderSaveAndClone()
    {
        var graph = new Graph { Instructions = "Choose a source.\nThen check the scale." };
        var source = graph.AddGlobal(new GlobalVariable { Name = "source", Description = "$path <file> & Ω\nSecond line" });
        graph.AddGlobal(new GlobalVariable { Name = "scale", DataType = typeof(int), Value = 2 });
        source.Name = "path";
        graph.Globals.Reverse();

        var restored = WorkflowSerializer.Deserialize(WorkflowSerializer.Serialize(graph), StandardNodes.Create());
        var copy = restored.Clone();
        Assert.Equal(graph.Instructions, copy.Instructions);
        Assert.Equal(new[] { "scale", "path" }, copy.Globals.Select(g => g.Name));
        Assert.Null(copy.Globals[0].Description);
        Assert.Equal(source.Description, copy.Globals[1].Description);
        copy.Globals[1].Description = "Changed";
        Assert.Equal(source.Description, restored.Globals[1].Description);
    }

    [Fact]
    public void BlankGuidanceIsOmittedAndInstructionsNeedNoGlobal()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph { Instructions = "Review the output." };
        var restored = WorkflowSerializer.Deserialize(WorkflowSerializer.Serialize(graph), registry);
        Assert.Equal(graph.Instructions, restored.Instructions);
        Assert.Empty(restored.Globals);

        graph.Instructions = "  ";
        graph.AddGlobal(new GlobalVariable { Name = "value", Description = "\r\n" });
        var json = WorkflowSerializer.Serialize(graph);
        Assert.DoesNotContain("\"Instructions\"", json);
        Assert.DoesNotContain("\"Description\"", json);
        var legacy = WorkflowSerializer.Deserialize(json, registry);
        Assert.Null(legacy.Instructions);
        Assert.Null(Assert.Single(legacy.Globals).Description);
    }

    [Fact]
    public void RoundTrip_PreservesGraph()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph { Name = "roundtrip" };
        graph.AddGlobal(new GlobalVariable { Name = "input1", DataType = typeof(int) });
        graph.AddGlobal(new GlobalVariable { Name = "scale", DataType = typeof(double), Value = 2.5 });

        var source = graph.AddNode(registry["field.flat"].Create());
        source.SetValue("width", new GlobalReference("input1"));
        source.Position = new PointF(10, 20);

        var extents = graph.AddNode(registry["extents.float32"].Create());
        extents.Position = new PointF(200, 40);

        graph.Connect(source.Output<IPlugField2D<float>>("field"), extents.Input<AnyRank<float>>("value"));

        var json = WorkflowSerializer.Serialize(graph);
        var restored = WorkflowSerializer.Deserialize(json, StandardNodes.Create());

        Assert.Equal("roundtrip", restored.Name);
        Assert.Equal(2, restored.Globals.Count);
        Assert.Equal(typeof(int), restored.Globals[0].DataType);
        Assert.Equal(2.5, (double)restored.Globals[1].Value!);

        var restoredSource = restored[source.Id];
        Assert.Equal("field.flat", restoredSource.Type.Id);
        Assert.IsType<GlobalReference>(restoredSource.GetRawValue("width"));
        Assert.Equal(10, restoredSource.Position.X);
        Assert.Equal(20, restoredSource.Position.Y);

        Assert.Single(restored.Connections);
        var connection = restored.Connections[0];
        Assert.Equal("field", connection.Source.Name);
        Assert.Equal("value", connection.Target.Name);
        Assert.Same(restoredSource, connection.SourceNode);
    }

    [Fact]
    public void RoundTrip_AnyTypedConnections_Preserve()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph { Name = "any" };
        var value = graph.AddNode(registry["value.int32"].Create());
        value.SetValue("value", 3);
        var coalesce = graph.AddNode(registry["null.coalesce"].Create());
        var isNull = graph.AddNode(registry["null.isnull"].Create());
        graph.Connect(value.Output<int>("value"), coalesce.Input<object>("value"));
        graph.Connect(coalesce.Output<object>("value"), isNull.Input<object>("value"));

        var json = WorkflowSerializer.Serialize(graph);
        var restored = WorkflowSerializer.Deserialize(json, StandardNodes.Create());

        Assert.Equal(2, restored.Connections.Count);
        var rCoalesce = restored[coalesce.Id];
        Assert.Equal("null.coalesce", rCoalesce.Type.Id);
        Assert.True(rCoalesce.Inputs[0].IsAny);
        Assert.True(rCoalesce.Outputs[0].IsAny);
        Assert.True(restored[isNull.Id].Inputs[0].IsAny);
    }

    [Fact]
    public void RoundTrip_PreservesScalarParameters()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var amount = graph.AddNode(registry["value.int32"].Create());
        amount.SetValue("value", 6);
        var save = graph.AddNode(registry["file.save"].Create());
        save.SetValue("path", "out.bin");

        var json = WorkflowSerializer.Serialize(graph);
        var restored = WorkflowSerializer.Deserialize(json, StandardNodes.Create());
        Assert.Equal(6, restored[amount.Id].GetValue<int>("value"));
        Assert.Equal("out.bin", restored[save.Id].GetValue<string>("path"));
    }

    [Fact]
    public void Deserialize_UnknownNodeType_SkipsAndReports()
    {
        const string json = """{ "Nodes": [ { "Id": "n1", "Type": "value.int32" }, { "Id": "n2", "Type": "no.such.type" } ] }""";
        var reported = new List<string>();
        var restored = WorkflowSerializer.Deserialize(json, StandardNodes.Create(), reported.Add);

        Assert.Single(restored.Nodes);
        Assert.Contains("n1", restored.Nodes.Single().Id);
        Assert.Single(reported);
        Assert.Contains("no.such.type", reported[0]);
    }

    [Fact]
    public void Deserialize_WrongFormat_Throws()
    {
        const string json = """{ "Format": "unsupported/99", "Nodes": [] }""";
        Assert.Throws<InvalidWorkflowException>(() => WorkflowSerializer.Deserialize(json, StandardNodes.Create()));
    }

    [Fact]
    public void Deserialize_BadConnection_SkipsAndReports()
    {
        const string json = """{ "Nodes": [ { "Id": "n1", "Type": "value.int32" }, { "Id": "n2", "Type": "value.int32" } ], "Connections": [ { "From": "n1.value", "To": "n2.in" } ] }""";
        var reported = new List<string>();
        var restored = WorkflowSerializer.Deserialize(json, StandardNodes.Create(), reported.Add);

        Assert.Equal("value.int32",restored["n1"].Type.Id);
        Assert.Equal("value.int32",restored["n2"].Type.Id);
        Assert.Empty(restored.Connections);
        Assert.Single(reported);
        Assert.Contains("n2.in", reported[0]);
    }

    [Fact]
    public void Deserialize_LegacyNegativeMinMaxOnUnsignedPreview_DegradesToDefault()
    {
        // Legacy files stored the 'auto' min/max as -1 (a double). Now that min/max are typed to the
        // element type, a negative value no longer fits an unsigned slot and must degrade to the
        // type default (0) instead of failing the whole load.
        const string json = """{ "Nodes": [ { "Id": "n1", "Type": "rasterize.uint8", "Params": { "min": "-1", "max": "20" } } ] }""";
        var restored = WorkflowSerializer.Deserialize(json, StandardNodes.Create());
        var node = restored["n1"];
        Assert.Equal(0, node.GetValue<byte>("min"));    // -1 -> out of range for byte -> default (auto)
        Assert.Equal(20, node.GetValue<byte>("max"));   // 20 fits in byte -> preserved
    }

    [Fact]
    public void SaveLoad_RoundTripsThroughDisk()
    {
        var path = Path.Combine(Path.GetTempPath(), $"workflow-{Guid.NewGuid():N}.json");
        try
        {
            var graph = new Graph { Name = "disk" };
            var node = graph.AddNode(StandardNodes.Create()["value.string"].Create());
            node.SetValue("value", "hello");
            WorkflowSerializer.Save(graph, path);

            var restored = WorkflowSerializer.Load(path, StandardNodes.Create());
            Assert.Equal("disk", restored.Name);
            Assert.Equal("hello", restored[node.Id].GetValue<string>("value"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RoundTrip_PreservesNodeWidthHeightAndCentreSplitBar()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var import = graph.AddNode(registry["file.exists"].Create());
        import.SetValue("path", "in.bin");
        import.Width = 320f;
        import.Height = 180f;
        import.SplitRatio = 0.3f;

        var json = WorkflowSerializer.Serialize(graph);
        Assert.Contains("\"Width\"", json);
        Assert.Contains("\"Height\"", json);
        Assert.Contains("\"SplitRatio\"", json);

        var restored = WorkflowSerializer.Deserialize(json, StandardNodes.Create());
        Assert.Equal(320f, restored[import.Id].Width);
        Assert.Equal(180f, restored[import.Id].Height);
        Assert.Equal(0.3f, restored[import.Id].SplitRatio, precision: 4);
    }

    [Fact]
    public void RoundTrip_DefaultLayout_StaysAtDefaults()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var node = graph.AddNode(registry["value.int32"].Create());

        var restored = WorkflowSerializer.Deserialize(WorkflowSerializer.Serialize(graph), StandardNodes.Create());
        Assert.Equal(200f, restored[node.Id].Width);
        Assert.Equal(96f, restored[node.Id].Height);
        Assert.Equal(0.5f, restored[node.Id].SplitRatio, precision: 4);
    }

    [Fact]
    public void RoundTrip_PreservesTextNodeText()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var note = graph.AddNode(registry["meta.note"].Create());
        ((TextNode)note).Text = "line one\nline two";
        note.Height = 200f;

        var json = WorkflowSerializer.Serialize(graph);
        Assert.Contains("line two", json);
        Assert.Contains("\"Height\"", json);

        var restored = WorkflowSerializer.Deserialize(json, StandardNodes.Create());
        var rNote = Assert.IsType<TextNode>(restored[note.Id]);
        Assert.Equal("line one\nline two", rNote.Text);
        Assert.Equal(200f, rNote.Height);
    }

    [Fact]
    public void Deserialize_LegacyFileWithoutLayout_UsesDefaults()
    {
        const string json = """{ "Nodes": [ { "Id": "n1", "Type": "value.int32", "X": 10, "Y": 20 } ] }""";
        var restored = WorkflowSerializer.Deserialize(json, StandardNodes.Create());
        var node = restored["n1"];
        Assert.Equal(200f, node.Width);
        Assert.Equal(96f, node.Height);
        Assert.Equal(0.5f, node.SplitRatio, precision: 4);
    }

    [Fact]
    public void RoundTrip_PreservesCustomNameAndHideUnconnectedPorts()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var value = graph.AddNode(registry["value.int32"].Create());
        value.CustomName = "My source";
        value.HideUnconnectedPorts = true;

        var json = WorkflowSerializer.Serialize(graph);
        Assert.Contains("\"CustomName\"", json);
        Assert.Contains("\"HideUnconnectedPorts\"", json);

        var restored = WorkflowSerializer.Deserialize(json, StandardNodes.Create());
        Assert.Equal("My source", restored[value.Id].CustomName);
        Assert.True(restored[value.Id].HideUnconnectedPorts);
    }

    [Fact]
    public void RoundTrip_PreservesConnectionWaypoints()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var value = graph.AddNode(registry["value.int32"].Create());
        value.SetValue("value", 1);
        var math = graph.AddNode(MathNodeTypes.Add(typeof(int)).Create());
        var connection = graph.Connect(value.Output<int>("value"), math.GetPort("a") as InputPort ?? throw new InvalidOperationException("no input 'a'"));
        connection.Points.Add((10.5, 20.25));
        connection.Points.Add((-3.0, 0.0));

        var json = WorkflowSerializer.Serialize(graph);
        var restored = WorkflowSerializer.Deserialize(json, StandardNodes.Create());
        Assert.Single(restored.Connections);
        var restoredConnection = restored.Connections[0];
        Assert.Equal(2, restoredConnection.Points.Count);
        Assert.Equal((10.5, 20.25), restoredConnection.Points[0]);
        Assert.Equal((-3.0, 0.0), restoredConnection.Points[1]);
    }

    [Fact]
    public void Deserialize_FileWithoutWaypoints_YieldsEmptyPoints()
    {
        // A workflow file written before waypoint support carries no "Points" arrays; the wire
        // must still load (with no waypoints) rather than fail.
        const string json = """{ "Nodes": [ { "Id": "n1", "Type": "value.int32" }, { "Id": "n2", "Type": "math.add.int32" } ], "Connections": [ { "From": "n1.value", "To": "n2.a" } ] }""";
        var reported = new List<string>();
        var restored = WorkflowSerializer.Deserialize(json, StandardNodes.Create(), reported.Add);
        Assert.Empty(reported);
        var connection = Assert.Single(restored.Connections);
        Assert.Empty(connection.Points);
    }
}
