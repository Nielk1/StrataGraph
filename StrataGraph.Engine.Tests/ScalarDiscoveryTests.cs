using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Engine.Tests;

public class ScalarDiscoveryTests
{
    public enum Mode { Idle, Active }

    [NodeExport]
    public sealed class PluginType : NodeType
    {
        public PluginType() : base("test.scalar.discovery") { }
        public override string Name => "Discovery fixture";
        public override IReadOnlyList<PortSpec> Inputs { get; } =
        [
            new PortSpec("rates", typeof(decimal[,])),
            new PortSpec("mode", typeof(Mode)),
            new PortSpec("destination", typeof(string), "", new FilePathEditor
            {
                IsSave = true, Filter = "Plugin maps|*.testmap|All files|*.*"
            }, null)
        ];
        public override Node Create() => throw new NotSupportedException();
    }

    [Fact]
    public void PluginPortsDriveNumericFamiliesAndQualifiedEnumNames()
    {
        var registry = StandardNodes.Create(typeof(PluginType).Assembly);
        foreach (var prefix in new[] { "value", "cast", "extents", "math.add", "rasterize" })
        {
            Assert.True(registry.Contains(prefix + ".decimal"), prefix);
            Assert.True(registry.Contains(prefix + ".uint4"), prefix);
        }
        Assert.Equal(3.5m, MathDispatch.Binary(1.5m, 2, typeof(decimal), MathBinaryOp.Add));
        Assert.Equal(new UInt4(1), MathDispatch.Binary(new UInt4(15), 2, typeof(UInt4), MathBinaryOp.Add));

        var graph = new Graph();
        graph.AddGlobal(new GlobalVariable { Name = "mode", DataType = typeof(Mode), Value = Mode.Active });
        var json = WorkflowSerializer.Serialize(graph);
        Assert.Equal(TypeDisplay.Token(typeof(Mode)),
            System.Text.Json.Nodes.JsonNode.Parse(json)!["Globals"]![0]!["Type"]!.GetValue<string>());
        Assert.Equal(Mode.Active, WorkflowSerializer.Deserialize(json, registry).Globals.Single().Value);
        Assert.NotEqual(TypeDisplay.Id(typeof(Mode)), TypeDisplay.Id(typeof(Other.Mode)));
    }

    private static class Other { public enum Mode { Idle } }

    [Fact]
    public void PlainAndFilteredValuesCoexistAndPreserveThePluginPicker()
    {
        var registry = StandardNodes.Create(typeof(PluginType).Assembly);
        Assert.False(registry.Contains("file.path"));
        Assert.IsType<TextEditor>(registry["value.string"].Inputs.Single().Editor);
        Assert.True(Assert.IsType<FilePathEditor>(registry["value.string.directory"].Inputs.Single().Editor).IsDirectory);
        Assert.False(Assert.IsType<FilePathEditor>(registry["value.string.file"].Inputs.Single().Editor).IsSave);
        var editor = Assert.IsType<FilePathEditor>(registry["test.scalar.discovery"].Inputs.Last().Editor);
        var id = ValueNodeRegistration.IdFor(typeof(string), editor)!;
        Assert.False(StandardNodes.Create().Contains(id));
        Assert.Equal(id, ValueNodeRegistration.IdFor(typeof(string),
            new FilePathEditor { IsSave = true, Filter = "Localized caption|*.testmap|Everything|*.*" }));
        var graph = new Graph();
        graph.AddGlobal(new GlobalVariable { Name = "destination", Value = "demo.testmap" });
        graph.AddNode(registry[id].Create()).SetPin("value", "destination");
        var copy = WorkflowSerializer.Deserialize(WorkflowSerializer.Serialize(graph), registry).Clone();
        var file = Assert.IsType<FilePathEditor>(copy.Globals.Single().EffectiveEditor);
        Assert.True(file.IsSave);
        Assert.Equal(editor.Filter, file.Filter);
        Assert.Equal("demo.testmap", copy.Nodes.Single().GetValue("value"));
    }

    [Fact]
    public void RestoreUsesTheActualPinBeforeParsingStaleDeclarations()
    {
        var graph = WorkflowSerializer.Deserialize("""
            {
              "Globals": [
                {"Name":"src","Type":"String","Value":"demo.ter","Editor":{"Kind":"text"}},
                {"Name":"amount","Type":"String","Value":"7","Editor":{"Kind":"text"}},
                {"Name":"factor","Type":"Double","Value":"0.125"}
              ],
              "Nodes": [
                {"Id":"import","Type":"battlezone.ter.import","Params":{"path":"$src"}},
                {"Id":"val","Type":"value.int","Params":{"value":"$amount"}}
              ]
            }
            """, StandardNodes.Create());
        var editor = Assert.IsType<FilePathEditor>(graph.Globals[0].EffectiveEditor);
        Assert.Contains("*.ter", editor.DialogFilter);
        Assert.Equal(typeof(int), graph.Globals[1].DataType);
        Assert.Equal(7, graph.Globals[1].Value);
        Assert.IsType<NumberEditor>(graph.Globals[1].EffectiveEditor);
        Assert.Equal(0.125, graph.Globals[2].Value);
        Assert.Equal("value.int32", graph["val"].Type.Id);
    }

    [Fact]
    public void EditorFollowsSharedPinsAndConflictsLeaveThePreviousPinIntact()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var path = graph.AddGlobal(new GlobalVariable { Name = "path", Value = "map.ter" });
        graph.AddGlobal(new GlobalVariable { Name = "amount", Value = "7" });
        var plain = graph.AddNode(registry["value.string"].Create());
        var picker = graph.AddNode(registry["battlezone.ter.import"].Create());
        var number = graph.AddNode(registry["value.int32"].Create());
        picker.SetPin("path", "path");
        plain.SetPin("value", "path");
        Assert.IsType<FilePathEditor>(path.EffectiveEditor);
        number.SetPin("value", "amount");
        Assert.Throws<InvalidWorkflowException>(() => number.SetPin("value", "path"));
        Assert.Equal(7, number.GetValue("value"));
        Assert.Equal("map.ter", path.Value);
        Assert.Throws<InvalidOperationException>(() => path.DataType = typeof(int));
        var second = graph.AddNode(registry["battlezone.trn2.import"].Create());
        second.SetPin("path", "path");
        var combined = Assert.IsType<FilePathEditor>(path.EffectiveEditor).DialogFilter;
        Assert.Contains("*.ter", combined);
        Assert.Contains("*.trn", combined);
        Assert.Single(combined.Split('|'), part => part == "*.*");
        var directory = graph.AddNode(registry["file.directory.exists"].Create());
        Assert.Throws<InvalidWorkflowException>(() => directory.SetPin("path", "path"));
        second.ClearPin("path");
        Assert.DoesNotContain("*.trn", Assert.IsType<FilePathEditor>(path.EffectiveEditor).DialogFilter);
        picker.ClearPin("path");
        Assert.IsType<TextEditor>(path.EffectiveEditor);
        picker.SetPin("path", "path");
        graph.RemoveNode(picker);
        Assert.IsType<TextEditor>(path.EffectiveEditor);
    }

    [Fact]
    public void LegacyValueAndPathNodesUpgradeBothEndsOfWiresOnce()
    {
        var registry = StandardNodes.Create();
        var graph = WorkflowSerializer.Deserialize("""
            {
              "Nodes":[
                {"Id":"first","Type":"file.path","Params":{"path":"demo.ter"}},
                {"Id":"second","Type":"file.path"},
                {"Id":"v","Type":"value.float","Params":{"value":"0.25"}},
                {"Id":"b","Type":"value.byte","Params":{"value":"9"}}
              ],
              "Connections":[{"From":"first.path","To":"second.path","Points":[[12,30]]}]
            }
            """, registry, issue => throw new InvalidDataException(issue));
        var json = WorkflowSerializer.Serialize(graph);
        Assert.DoesNotContain("file.path", json);
        var copy = WorkflowSerializer.Deserialize(json, registry);
        Assert.Equal("value.string.file", copy["first"].Type.Id);
        Assert.Equal("demo.ter", copy["first"].GetValue("value"));
        Assert.Equal("value.float32", copy["v"].Type.Id);
        Assert.Equal("value.uint8", copy["b"].Type.Id);
        var wire = Assert.Single(copy.Connections);
        Assert.Equal("first.value", wire.Source.FullName);
        Assert.Equal("second.value", wire.Target.FullName);
        Assert.Single(wire.Points);
    }
}
