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
    /// <summary>A source node whose single "value" output carries <paramref name="value"/>, typed by its runtime type.</summary>
    private static Node Source(string id, object value)
        => new TestFunctionNodeType(id, null,
            new[] { new PortSpec("value", value.GetType()) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value })).Create();

    /// <summary>
    /// Feeds the per-bit <paramref name="bitValues"/> to the packer (bit 0 is <c>bitValues[0]</c>, least
    /// significant) and pulls its "value". A null entry leaves that bit unconnected (treated as false).
    /// </summary>
    private static async Task<object?> Pull(string packId, params object?[] bitValues)
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry[packId].Create());
        for (int i = 0; i < bitValues.Length; i++)
        {
            if (bitValues[i] is null) continue;
            var source = graph.AddNode(Source($"test.bit{i}", bitValues[i]!));
            graph.Connect((OutputPort)source.Outputs.First(p => p.Name == "value"),
                          (InputPort)node.Inputs.First(p => p.Name == $"bit{i}"));
        }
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

        Assert.Equal(typeof(AnyRank<byte>), registry["pack.uint8"].Outputs[0].DataType);
        Assert.Equal(typeof(AnyRank<UInt4>), registry["pack.uint4"].Outputs[0].DataType);
        Assert.Equal("Pack", registry["pack.uint8"].Group);
        Assert.Equal(typeof(AnyRank<bool>), registry["pack.uint8"].Inputs[0].DataType);
        Assert.Equal(8, registry["pack.uint8"].Inputs.Count);   // one Bool[*] input per bit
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
    public async Task ScalarBits_PackToScalar()
    {
        // bit 0, 2 and 7 set → 1 + 4 + 128 = 133
        Assert.Equal((byte)133, await Pull("pack.uint8", true, false, true, false, false, false, false, true));
    }

    [Fact]
    public async Task AllTrue_GivesTheMaxValue()
    {
        Assert.Equal((byte)0xFF, await Pull("pack.uint8", true, true, true, true, true, true, true, true));
        Assert.Equal(new UInt4(0xF), await Pull("pack.uint4", true, true, true, true));
    }

    [Fact]
    public async Task ArrayBits_PackToArrays()
    {
        // two cells: bit0+bit7 high in cell 0 (1+128=129), bit3 high in cell 1 (8) → byte[2]
        var bit0 = new[] { true, false };
        var bit3 = new[] { false, true };
        var bit7 = new[] { true, false };
        Assert.Equal(new byte[] { 129, 8 }, (byte[])await Pull("pack.uint8", bit0, null, null, bit3, null, null, null, bit7)!);
    }

    [Fact]
    public async Task ArrayBits_Pack2D()
    {
        // a 2x2 grid: bit0 set at [1,1] (1), bit3 set at [0,0] (8) → UInt4[2,2]
        var bit0 = new bool[2, 2] { { false, false }, { false, true } };
        var bit3 = new bool[2, 2] { { true, false }, { false, false } };
        var result = (UInt4[,])await Pull("pack.uint4", bit0, null, null, bit3)!;
        Assert.Equal(new UInt4(8), result[0, 0]);
        Assert.Equal(new UInt4(1), result[1, 1]);
        Assert.Equal(new UInt4(0), result[0, 1]);
    }

    [Fact]
    public async Task TransformedField_FeedsABit()
    {
        // A Y-flipped bool map (as the TER import emits for 'cliff'/'water') feeds bit 0. The only true
        // cell is inner [1,0]; FlipY moves it to output [0,0]. The packer must honour the transform rather
        // than reject the field — a Transformed2D<bool> is an IPlugField2D<bool>, not a native System.Array.
        var map = new bool[2, 2];
        map[1, 0] = true;
        IPlugField2D<bool> field = Transformed2D<bool>.FlipYArray(map);

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry["pack.uint4"].Create());
        var source = graph.AddNode(new TestFunctionNodeType("test.cliff", null,
            new[] { new PortSpec("value", typeof(IPlugField2D<bool>)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = field })).Create());
        graph.Connect((OutputPort)source.Outputs.First(p => p.Name == "value"),
                      (InputPort)node.Inputs.First(p => p.Name == "bit0"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);

        var result = Assert.IsType<UInt4[,]>((object)evaluator.TryGetOutput(node, "value")!);
        Assert.Equal(new UInt4(1), result[0, 0]);
        Assert.Equal(new UInt4(0), result[0, 1]);
        Assert.Equal(new UInt4(0), result[1, 0]);
        Assert.Equal(new UInt4(0), result[1, 1]);
    }

    [Fact]
    public void ZeroDimField_IsASingleBit()
    {
        // A 0D bool field (IPlugField<bool>) carries one value: it packs as a set bit, not "false by default".
        var bit0 = new PlugAdapter0D<bool>(true);
        object packed = BitPack.PackBits(new object?[] { bit0, null, null, null }, typeof(UInt4), 4);
        Assert.Equal(new UInt4(1), packed);
    }

    [Fact]
    public async Task MixedRank_HighestRankWins_LowerBroadcasts()
    {
        // bit0/bit1/bit3 are scalars, bit2 is a Bool[3] → UInt4[3]; the scalars broadcast across it
        var bit2 = new[] { true, false, true };
        var result = (UInt4[])await Pull("pack.uint4", true, false, bit2, false)!;
        // cell 0: 1+4=5, cell 1: 1, cell 2: 1+4=5
        Assert.Equal(new[] { new UInt4(5), new UInt4(1), new UInt4(5) }, result);
    }

    [Fact]
    public async Task UnconnectedBits_AreFalse()
    {
        // only bit0 is connected (true) → 1
        Assert.Equal((byte)1, await Pull("pack.uint8", true, null, null, null, null, null, null, null));
    }

    [Fact]
    public void NonBoolSource_CannotConnect()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry["pack.uint8"].Create());
        var source = graph.AddNode(new TestFunctionNodeType("test.badbit", null,
            new[] { new PortSpec("value", typeof(int)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = 5 })).Create());
        Assert.Throws<TypeMismatchException>(() => graph.Connect(
            (OutputPort)source.Outputs.First(p => p.Name == "value"),
            (InputPort)node.Inputs.First(p => p.Name == "bit0")));
    }

    [Fact]
    public async Task NoInputs_PassesThroughNull()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry["pack.uint8"].Create());
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        Assert.Null(evaluator.TryGetOutput(node, "value"));
        Assert.Equal(NodeStatus.Nulled, node.Status);
    }
}