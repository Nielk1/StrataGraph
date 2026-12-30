using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Engine.Tests;

public class BroadcastTests
{
    private static readonly NodeRegistry Registry = StandardNodes.Create();

    // Declare actual concrete ranks so these tests exercise the wire filter as well as evaluation.
    private static void Wire(Graph graph, Node node, string port, object value, Type? type = null)
    {
        var source = graph.AddNode(new TestFunctionNodeType("test.source", null,
            [new PortSpec("out", type ?? value.GetType())],
            (_, _) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?> { ["out"] = value })).Create());
        graph.Connect((OutputPort)source.Outputs.Single(), node.Inputs.OfType<InputPort>().Single(p => p.Name == port));
    }

    private static async Task<object?> Run(string id, string output, params (string Name, object Value)[] inputs)
    {
        var graph = new Graph();
        var node = graph.AddNode(Registry[id].Create());
        foreach (var (name, value) in inputs) Wire(graph, node, name, value);
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        return evaluator.TryGetOutput(node, output);
    }

    [Fact]
    public async Task LogicRepeatsLeadingAxesInEitherOrder()
    {
        var row = new[] { false, true };
        var cube = new bool[,,] { { { true, false }, { false, true } }, { { true, true }, { false, false } } };
        var expected = new bool[,,] { { { false, false }, { false, true } }, { { false, true }, { false, false } } };
        Assert.Equal(expected, Assert.IsType<bool[,,]>(await Run("logic.and", "value", ("a", row), ("b", cube))));
        Assert.Equal(expected, Assert.IsType<bool[,,]>(await Run("logic.and", "value", ("a", cube), ("b", row))));
        Assert.Equal(row, Assert.IsType<bool[]>(await Run("logic.and", "value", ("a", row), ("b", true))));
    }

    [Fact]
    public void SingletonEmptyAndHighRankAxes()
    {
        var columns = new int[,] { { 10 }, { 20 } };
        var sums = MathOps.Binary<int>(columns, new[] { 1, 2 }, (a, b) => a + b);
        Assert.Equal(new[,] { { 11, 12 }, { 21, 22 } }, Assert.IsType<int[,]>(sums));
        var empty = LogicOps.BinaryBool(new bool[2, 0], new bool[1], (a, b) => a || b);
        Assert.Equal(new[] { 2, 0 }, PlugField.ShapeOf(empty));
        var flags = CompareOps.Binary(new int[2, 1, 1, 2], new[] { 1, -1 }, (a, b) => a < b);
        Assert.Equal(new[] { true, false, true, false }, Assert.IsType<bool[,,,]>(flags).Cast<bool>());
        Assert.Throws<InvalidOperationException>(() => CompareOps.Binary(new int[3], new int[3, 2], (a, b) => a == b));
    }

    [Theory]
    [InlineData("logic.all", false, true)]
    [InlineData("logic.any", true, false)]
    public async Task ReductionsDistinguishEmptyFromMissing(string id, bool mixed, bool empty)
    {
        Assert.Equal(typeof(bool), Registry[id].Outputs.Single().DataType);
        Assert.Equal(mixed, await Run(id, "value", ("value", new[,] { { true, false } })));
        Assert.Equal(empty, await Run(id, "value", ("value", new bool[3, 0])));
        Assert.Equal(true, await Run(id, "value", ("value", true)));
        Assert.Equal(false, await Run(id, "value", ("value", false)));
        Assert.Null(await Run(id, "value"));
    }

    [Fact]
    public async Task ProbeChainPreservesShapeAndEachConsumerGetsItsOwnView()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(folder.FullName, "file.txt");
            File.WriteAllText(file, "test");
            var graph = new Graph();
            var trim = graph.AddNode(Registry["string.trim"].Create());
            var probe = graph.AddNode(Registry["file.exists"].Create());
            var first = graph.AddNode(Registry["value.bool"].Create());
            var all = graph.AddNode(Registry["logic.all"].Create());
            var any = graph.AddNode(Registry["logic.any"].Create());
            var paths = new string[,,] { { { " " + file, folder.FullName }, { file + ".missing", null! } } };
            Wire(graph, trim, "value", paths);
            graph.Connect(trim.Output<AnyRank<string>>("text"), probe.Input<AnyRank<string>>("path"));
            var result = probe.Output<AnyRank<bool>>("exists");
            graph.Connect(result, first.Input<bool>("value"));
            graph.Connect(result, all.Input<AnyRank<bool>>("value"));
            graph.Connect(result, any.Input<AnyRank<bool>>("value"));
            var evaluator = new GraphEvaluator(graph);
            Assert.True(await evaluator.PullAsync(first.Output<bool>("value")));
            Assert.False(await evaluator.PullAsync(all.Output<bool>("value")));
            Assert.True(await evaluator.PullAsync(any.Output<bool>("value")));
            var mask = Assert.IsType<bool[,,]>(await evaluator.PullAsync(result));
            Assert.Equal(new bool[,,] { { { true, false }, { false, false } } }, mask);
            paths[0, 0, 0] = file;
            var dirs = await Run("file.directory.exists", "exists", ("path", paths));
            Assert.Equal(new bool[,,] { { { false, true }, { false, false } } }, Assert.IsType<bool[,,]>(dirs));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void PinsAndLiteralsRemainScalarAfterReload()
    {
        var graph = new Graph();
        var global = graph.AddGlobal(new GlobalVariable { Name = "source", Value = "sample" });
        graph.AddNode(Registry["file.directory.exists"].Create()).SetPin("path", global.Name);
        graph.AddNode(Registry["compare.between"].Create()).SetValue("minimum", "2.5");
        var loaded = WorkflowSerializer.Deserialize(WorkflowSerializer.Serialize(graph), Registry);
        var path = Assert.Single(loaded.Globals);
        Assert.Equal(typeof(string), path.DataType);
        Assert.True(Assert.IsType<FilePathEditor>(path.EffectiveEditor).IsDirectory);
        Assert.Equal("sample", loaded.Nodes[0].GetValue("path"));
        Assert.Equal(2.5, loaded.Nodes[1].GetValue("minimum"));
        Assert.Equal(new[,] { { 1d, 2d } }, Assert.IsType<double[,]>(
            ValueConvert.Change(new[,] { { 1, 2 } }, typeof(AnyRank<double>))));
    }

    [Fact]
    public async Task StringsAndMasksKeepTrailingAxes()
    {
        var column = new[,] { { "a" }, { "b" } };
        var row = new[] { ".x", ".y" };
        var expected = new[,] { { "a.x", "a.y" }, { "b.x", "b.y" } };
        Assert.Equal(expected, Assert.IsType<string[,]>(await Run("string.concat", "text", ("value", column), ("other", row))));
        Assert.Equal(expected, Assert.IsType<string[,]>(await Run("string.path.changeextension", "path",
            ("value", column), ("extension", row))));
        Assert.Equal("ab", await Run("string.concat", "text", ("value", "a"), ("other", "b")));
        var choice = await Run("flow.switch", "value", ("condition", new[] { false, true }),
            ("whenTrue", column), ("whenFalse", "x"));
        Assert.Equal(new[,] { { "x", "a" }, { "x", "b" } }, Assert.IsType<string[,]>(choice));
    }

    [Theory]
    [InlineData("compare.between", "value")]
    [InlineData("flow.inrange", "inRange")]
    public async Task BoundsCanSupplyTheLargestRank(string id, string output)
    {
        var mask = await Run(id, output, ("value", 3d), ("minimum", new[] { 0d, 4d }),
            ("maximum", new[,] { { 5d }, { 6d } }));
        Assert.Equal(new[,] { { true, false }, { true, false } }, Assert.IsType<bool[,]>(mask));
    }

    [Fact]
    public async Task ChannelsAndPackingUseTheSameShapeRules()
    {
        var high = new byte[,] { { 1 }, { 2 } };
        var low = new byte[] { 3, 4 };
        var vectors = Assert.IsType<Vector2D<byte>[,]>(await Run(VectorNodeTypes.Id("compose", 2, typeof(byte)),
            "vector", ("x", high), ("y", low)));
        Assert.Equal(new Vector2D<byte>(2, 4), vectors[1, 1]);
        var packed = BitPack.PackValues("0:4|1:4", [high, low, new byte[99]], typeof(byte), 3);
        Assert.Equal(new byte[,] { { 0x13, 0x14 }, { 0x23, 0x24 } }, Assert.IsType<byte[,]>(packed));
    }

    private sealed class LazyRow : IPlugField1D<bool>
    {
        int IPlugField1D<bool>.Length => 2;
        bool IPlugField1D<bool>.this[int index] => index == 0 ? false : throw new InvalidOperationException("Unexpected read");
    }

    [Fact]
    public async Task FieldsKeepTheirKindAndReductionsShortCircuit()
    {
        var graph = new Graph();
        var all = graph.AddNode(Registry["logic.all"].Create());
        Wire(graph, all, "value", new LazyRow(), typeof(IPlugField1D<bool>));
        Assert.False(await new GraphEvaluator(graph).PullAsync(all.Output<bool>("value")));

        var field = PlugField.Wrap(new[,] { { " a " }, { " b " } });
        var trimmed = Assert.IsAssignableFrom<IPlugField2D<string>>(StringValues.Map(field, s => s?.Trim()));
        Assert.Equal("b", trimmed[1, 0]);
        var grid = MathOps.Binary<int>(PlugField.Wrap(new[,] { { 3 }, { 4 } }), new[] { 1, 2 }, (a, b) => a + b);
        Assert.Equal(6, Assert.IsAssignableFrom<IPlugField2D<int>>(grid)[1, 1]);
        Assert.Equal(5, MathOps.Binary<int>(PlugField.Wrap(3), 2, (a, b) => a + b));
        Assert.Equal(new[,] { { 3 } }, Assert.IsType<int[,]>(AnyRank.Coerce(PlugField.Wrap(3), 2)));
        Assert.Null(AnyRank.Coerce(new bool[0, 2], 0));
        Assert.Equal(new[] { 0 }, PlugField.ShapeOf(AnyRank.Coerce(new bool[2, 0], 1)!));
    }

    [Fact]
    public async Task StreamProbeMapsAndBranchReturnsASingleDecision()
    {
        using var stream = new MemoryStream([1]);
        var inputs = new StreamValue?[,] { { null, new(stream) } };
        var output = await Run("io.stream.hascontent", "hasContent", ("stream", inputs));
        Assert.Equal(new[,] { { false, true } }, Assert.IsType<bool[,]>(output));
        Assert.Equal(false, await Run("flow.branch", "condition", ("condition", output!)));
        Assert.Null(await Run("flow.branch", "condition", ("condition", Array.Empty<bool>())));
    }

    [Fact]
    public async Task DynamicSourceConvertsElementsWithoutLosingAxes()
    {
        var graph = new Graph();
        var source = (DocumentFieldNode)graph.AddNode(Registry["document.field"].Create());
        source.Bind(new float[,] { { -1, 0, 1, 2 } });
        var range = graph.AddNode(Registry["flow.inrange"].Create());
        graph.Connect(source.Output<object>("value"), range.Input<AnyRank<double>>("value"));
        var result = await new GraphEvaluator(graph).PullAsync(range.Output<AnyRank<bool>>("inRange"));
        Assert.Equal(new[,] { { false, true, true, false } }, Assert.IsType<bool[,]>(result));
    }
}
