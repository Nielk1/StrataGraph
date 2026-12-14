using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The "pack.{type}" bit-pack family: one node per unsigned integer with a countable value space, each
/// packing its bit-width of booleans (the last array dimension) into one value per row of the remaining
/// dimensions.
/// </summary>
public class BitPackTests
{
    private static Node Source(string id, object? value)
        => new TestFunctionNodeType(id, null,
            new[] { new PortSpec("value", typeof(object)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value })).Create();

    private static async Task<object?> Pull(string packId, object? value)
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(Source("test.bitsinput", value));
        var node = graph.AddNode(registry[packId].Create());
        graph.Connect(source.Output<object>("value"), node.Input<object>("bits"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        return evaluator.TryGetOutput(node, "value");
    }

    [Fact]
    public void Registry_HasAPackerPerUnsignedInt()
    {
        var registry = StandardNodes.Create();
        foreach (var id in new[] { "pack.uint4", "pack.uint8", "pack.uint16", "pack.uint32", "pack.uint64" })
            Assert.True(registry.Contains(id), $"missing {id}");

        Assert.Equal(typeof(byte), registry["pack.uint8"].Outputs[0].DataType);
        Assert.Equal(typeof(UInt4), registry["pack.uint4"].Outputs[0].DataType);
        Assert.Equal("Pack", registry["pack.uint8"].Group);
        Assert.True(registry["pack.uint8"].Inputs[0].IsAny);
    }

    [Theory]
    [InlineData(typeof(UInt4), 4)]
    [InlineData(typeof(byte), 8)]
    [InlineData(typeof(ushort), 16)]
    [InlineData(typeof(uint), 32)]
    [InlineData(typeof(ulong), 64)]
    [InlineData(typeof(sbyte), 0)]
    [InlineData(typeof(short), 0)]
    [InlineData(typeof(int), 0)]
    [InlineData(typeof(long), 0)]
    [InlineData(typeof(float), 0)]
    [InlineData(typeof(double), 0)]
    [InlineData(typeof(decimal), 0)]
    [InlineData(typeof(bool), 0)]
    [InlineData(typeof(string), 0)]
    public void BitCount_IsDerivedFromTheTypesValueSpace(Type type, int bits)
        => Assert.Equal(bits, BitPack.BitCount(type));

    [Fact]
    public async Task Pack8_BoolsToByte()
    {
        var bits = new bool[8] { true, false, true, false, false, false, false, true }; // bit0, bit2, bit7
        Assert.Equal((byte)(1 | (1 << 2) | (1 << 7)), await Pull("pack.uint8", bits)); // 1 + 4 + 128 = 133
    }

    [Fact]
    public async Task Pack4_BoolsToUInt4()
    {
        var bits = new bool[4] { true, true, false, true }; // bit0, bit1, bit3
        Assert.Equal(new UInt4(1 | (1 << 1) | (1 << 3)), await Pull("pack.uint4", bits)); // 1 + 2 + 8 = 11
    }

    [Fact]
    public async Task Pack16_BoolsToUInt16()
    {
        var bits = new bool[16];
        bits[0] = true;
        bits[15] = true;
        Assert.Equal((ushort)(1 | (1 << 15)), await Pull("pack.uint16", bits));
    }

    [Fact]
    public async Task Pack32_BoolsToUInt32()
    {
        var bits = new bool[32];
        bits[0] = true;
        bits[31] = true;
        Assert.Equal((uint)(1 | (1u << 31)), await Pull("pack.uint32", bits));
    }

    [Fact]
    public async Task Pack64_BoolsToUInt64()
    {
        var bits = new bool[64];
        bits[0] = true;
        bits[63] = true;
        Assert.Equal((ulong)(1 | (1UL << 63)), await Pull("pack.uint64", bits));
    }

    [Fact]
    public async Task AllTrue_GivesTheMaxValue()
    {
        Assert.Equal((byte)0xFF, await Pull("pack.uint8", new bool[8].Select(_ => true).ToArray()));
        Assert.Equal(new UInt4(0xF), await Pull("pack.uint4", new bool[4].Select(_ => true).ToArray()));
    }

    [Fact]
    public async Task Array2D_PacksEachLastDimensionRow()
    {
        // bool[2, 8]: two rows of 8 bits → byte[2]
        var bits = new bool[2, 8];
        bits[0, 0] = true;
        bits[0, 7] = true; // row 0 → 1 + 128 = 129
        bits[1, 3] = true; // row 1 → 8
        Assert.Equal(new byte[] { 129, 8 }, (byte[])await Pull("pack.uint8", bits)!);
    }

    [Fact]
    public async Task Array3D_PacksEachLastDimensionCell()
    {
        // bool[2, 3, 4]: a 2x3 grid of 4-bit values → UInt4[2,3]
        var bits = new bool[2, 3, 4];
        bits[0, 0, 0] = true; // [0,0] → 1
        bits[1, 2, 3] = true; // [1,2] → 8
        var result = (UInt4[,])await Pull("pack.uint4", bits)!;
        Assert.Equal(2, result.GetLength(0));
        Assert.Equal(3, result.GetLength(1));
        Assert.Equal(new UInt4(1), result[0, 0]);
        Assert.Equal(new UInt4(8), result[1, 2]);
        Assert.Equal(new UInt4(0), result[0, 1]);
    }

    [Fact]
    public async Task WrongBitCount_FailsNodeRed()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(Source("test.bitsinput", new bool[4])); // 4 bits, but pack.uint8 needs 8
        var node = graph.AddNode(registry["pack.uint8"].Create());
        graph.Connect(source.Output<object>("value"), node.Input<object>("bits"));
        var evaluator = new GraphEvaluator(graph);
        var ex = await Record.ExceptionAsync(async () => await evaluator.PullNodeAsync(node));
        Assert.IsType<NodeEvaluationException>(ex);
        Assert.Equal(NodeStatus.Failed, node.Status);
    }

    [Fact]
    public async Task NonBoolArray_FailsNodeRed()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(Source("test.bitsinput", new int[8] { 1, 0, 1, 0, 1, 0, 1, 0 }));
        var node = graph.AddNode(registry["pack.uint8"].Create());
        graph.Connect(source.Output<object>("value"), node.Input<object>("bits"));
        var evaluator = new GraphEvaluator(graph);
        var ex = await Record.ExceptionAsync(async () => await evaluator.PullNodeAsync(node));
        Assert.IsType<NodeEvaluationException>(ex);
        Assert.Equal(NodeStatus.Failed, node.Status);
    }

    [Fact]
    public async Task Null_PassesThroughNull()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(Source("test.bitsinput", null));
        var node = graph.AddNode(registry["pack.uint8"].Create());
        graph.Connect(source.Output<object>("value"), node.Input<object>("bits"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        Assert.Null(evaluator.TryGetOutput(node, "value"));
        Assert.Equal(NodeStatus.Nulled, node.Status);
    }
}