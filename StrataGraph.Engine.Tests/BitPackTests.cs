using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The "pack" family: a "Bit Pack {type}" (valueIndex:bitWidth pattern) and a "Bit Pack (bitstring) {type}"
/// (Python-bitstring pattern) per unsigned integer. Each packs its value inputs into one value, driven by a
/// pattern (default: the least-significant bit of every value, in input order), pre-filled in the pattern input.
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
    /// Feeds the <paramref name="valueValues"/> to the packer's value inputs (value 0 is the first) and an
    /// optional <paramref name="pattern"/>, then pulls its "value". A null entry leaves that value unconnected.
    /// </summary>
    private static async Task<object?> Pull(string packId, string? pattern, params object?[] valueValues)
    {
        var graph = new Graph();
        var registry = TestGraphs.NumericRegistry();
        var node = graph.AddNode(registry[packId].Create());
        if (pattern is not null)
            node.SetValue("pattern", pattern);
        for (int i = 0; i < valueValues.Length; i++)
        {
            if (valueValues[i] is null) continue;
            var source = graph.AddNode(Source($"test.value{i}", valueValues[i]!));
            graph.Connect((OutputPort)source.Outputs.First(p => p.Name == "value"),
                          (InputPort)node.Inputs.First(p => p.Name == $"value{i}"));
        }
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        return evaluator.TryGetOutput(node, "value");
    }

    [Fact]
    public void Registry_HasAPackerPerUnsignedInt()
    {
        var registry = TestGraphs.NumericRegistry();
        foreach (var id in new[] { "pack.uint4", "pack.uint8", "pack.uint16", "pack.uint32", "pack.uint64" })
            Assert.True(registry.Contains(id), $"missing {id}");

        Assert.Equal(typeof(AnyRank<byte>), registry["pack.uint8"].Outputs[0].DataType);
        Assert.Equal("Bit Pack", registry["pack.uint8"].Group);

        // The first input is the pack pattern (a settable string); the rest are the values.
        var inputs = registry["pack.uint8"].Inputs;
        Assert.Equal(9, inputs.Count);              // pattern + value0..value7
        Assert.Equal("pattern", inputs[0].Name);
        Assert.Equal(typeof(string), inputs[0].DataType);
        Assert.True(inputs[0].IsSettable);
        Assert.Equal("value0", inputs[1].Name);
        Assert.True(inputs[1].IsAny);
        Assert.Equal("value7", inputs[8].Name);

        Assert.Equal(5, registry["pack.uint4"].Inputs.Count);   // pattern + value0..value3
    }

    [Fact]
    public void PaletteDescription_IsAShorterOneLinerThanTheFullDescription()
    {
        var registry = TestGraphs.NumericRegistry();
        foreach (var id in new[] { "pack.uint4", "pack.uint8", "pack.uint16", "pack.uint32", "pack.uint64",
                                   "pack.bitstring.uint4", "pack.bitstring.uint8", "pack.bitstring.uint16", "pack.bitstring.uint32", "pack.bitstring.uint64" })
        {
            var full = registry[id].Description!;
            var palette = registry[id].PaletteDescription!;
            Assert.False(string.IsNullOrWhiteSpace(palette), $"{id}: palette description should not be empty");
            Assert.True(palette.Length < full.Length, $"{id}: palette description ({palette.Length}) should be shorter than the full description ({full.Length})");
            // The palette one-liner drops the long-form detail (the "Pre-filled with the default." clause).
            Assert.DoesNotContain("Pre-filled with the default", palette);
        }
    }

    [Fact]
    public void PaletteDescription_DefaultsToTheFullDescription()
    {
        var registry = TestGraphs.NumericRegistry();
        // A node type that does not override PaletteDescription: it should equal the full description (which may be null).
        foreach (var id in new[] { "value.int32", "extents.int16", "cast.int16", "split.vector3d[,].uint8[,]", "compose.vector3d[,].uint8[,]" })
        {
            var d = registry[id].Description;
            var p = registry[id].PaletteDescription;
            Assert.True(d == null && p == null || d != null && p != null && d == p, $"{id}: default PaletteDescription should equal Description (got '{p}' vs '{d}')");
        }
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
    public void ParsePattern_Default_IsOneBitPerValueInOrder()
    {
        var (segments, total) = BitPack.ParsePattern(null, 4, 8);
        Assert.Equal(4, segments.Count);
        Assert.Equal(4, total);
        // Most-significant first: value 3, then 2, then 1, then 0 - one bit each.
        Assert.Equal(3, segments[0].index);
        Assert.Equal(1, segments[0].width);
        Assert.Equal(0, segments[3].index);
    }

    [Fact]
    public void ParsePattern_BlankString_IsTheDefault()
    {
        var (segments, total) = BitPack.ParsePattern("   ", 4, 8);
        Assert.Equal(4, segments.Count);
        Assert.Equal(4, total);
    }

    [Fact]
    public void ParsePattern_Segments_Parse()
    {
        var (segments, total) = BitPack.ParsePattern("3:2|1:1", 4, 8);
        Assert.Equal(2, segments.Count);
        Assert.Equal(3, total);
        Assert.Equal(3, segments[0].index);
        Assert.Equal(2, segments[0].width);
        Assert.Equal(1, segments[1].index);
        Assert.Equal(1, segments[1].width);
    }

    [Fact]
    public void ParsePattern_Overflow_Throws()
        => Assert.Throws<ArgumentException>(() => BitPack.ParsePattern("0:8|1:8", 8, 8));

    [Fact]
    public void ParsePattern_OutOfRangeIndex_Throws()
        => Assert.Throws<ArgumentException>(() => BitPack.ParsePattern("9:1", 4, 8));

    [Fact]
    public void ParsePattern_Malformed_Throws()
        => Assert.Throws<FormatException>(() => BitPack.ParsePattern("abc", 4, 8));

    [Fact]
    public async Task Default_PacksTheLsbOfEachValueInOrder()
    {
        // value 0, 2 and 7 carry an odd low bit -> bits 0, 2 and 7 -> 1 + 4 + 128 = 133
        Assert.Equal((byte)133, await Pull("pack.uint8", null, 1, 0, 1, 0, 0, 0, 0, 1));
    }

    [Fact]
    public async Task Default_UsesOnlyTheLsbOfEachValue()
    {
        // value0 = 5 (..101), value2 = 6 (..110), value7 = 3 (..011): only each value's low bit is taken
        // -> bit 0 = 1, bit 2 = 0, bit 7 = 1 -> 1 + 0 + 128 = 129
        Assert.Equal((byte)129, await Pull("pack.uint8", null, 5, null, 6, null, null, null, null, 3));
    }

    [Fact]
    public async Task Pattern_Explicit_SizesAndOrder()
    {
        // "1:4|0:4": value 1's low 4 bits in bits 4-7, value 0's low 4 bits in bits 0-3.
        // value0 = 5 (0101), value1 = 3 (0011) -> (3 << 4) | 5 = 48 + 5 = 53
        Assert.Equal((byte)53, await Pull("pack.uint8", "1:4|0:4", 5, 3));
    }

    [Fact]
    public async Task Pattern_TakesOnlyTheLowBits()
    {
        // "0:3": value 0's low 3 bits. value0 = 23 (10111) -> low 3 bits = 111 = 7
        Assert.Equal((byte)7, await Pull("pack.uint8", "0:3", 23));
    }

    [Fact]
    public async Task ArrayValues_PackPerElement()
    {
        // default: value 1 -> bit 1, value 0 -> bit 0. value 0 is [1,0,1]; value 1 is a scalar 1 (broadcast).
        // cell0: 1 + 2 = 3, cell1: 0 + 2 = 2, cell2: 1 + 2 = 3
        var result = (UInt4[])await Pull("pack.uint4", null, new[] { 1, 0, 1 }, (byte)1)!;
        Assert.Equal(new[] { new UInt4(3), new UInt4(2), new UInt4(3) }, result);
    }

    [Fact]
    public async Task NoValues_PassesThroughNull()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry["pack.uint8"].Create());
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        Assert.Null(evaluator.TryGetOutput(node, "value"));
        Assert.Equal(NodeStatus.Nulled, node.Status);
    }

    [Fact]
    public async Task BadPattern_FaultsTheNode()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry["pack.uint8"].Create());
        node.SetValue("pattern", "abc");
        var source = graph.AddNode(Source("test.value0", 1));
        graph.Connect((OutputPort)source.Outputs.First(p => p.Name == "value"),
                      (InputPort)node.Inputs.First(p => p.Name == "value0"));
        var evaluator = new GraphEvaluator(graph);
        await Assert.ThrowsAnyAsync<Exception>(async () => await evaluator.PullNodeAsync(node));
        Assert.Equal(NodeStatus.Failed, node.Status);
    }

    [Fact]
    public async Task OverflowPattern_FaultsTheNode()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry["pack.uint8"].Create());
        node.SetValue("pattern", "0:8|1:8");   // 16 bits into a byte -> fault
        var s0 = graph.AddNode(Source("test.value0", 1));
        var s1 = graph.AddNode(Source("test.value1", 2));
        graph.Connect((OutputPort)s0.Outputs.First(p => p.Name == "value"),
                      (InputPort)node.Inputs.First(p => p.Name == "value0"));
        graph.Connect((OutputPort)s1.Outputs.First(p => p.Name == "value"),
                      (InputPort)node.Inputs.First(p => p.Name == "value1"));
        var evaluator = new GraphEvaluator(graph);
        await Assert.ThrowsAnyAsync<Exception>(async () => await evaluator.PullNodeAsync(node));
        Assert.Equal(NodeStatus.Failed, node.Status);
    }

    [Fact]
    public async Task NonNumericValue_FaultsTheNode()
    {
        // Any-typed inputs connect freely; a value that is not a non-negative number faults at pack time.
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry["pack.uint8"].Create());
        var source = graph.AddNode(Source("test.value0", "hello"));
        graph.Connect((OutputPort)source.Outputs.First(p => p.Name == "value"),
                      (InputPort)node.Inputs.First(p => p.Name == "value0"));
        var evaluator = new GraphEvaluator(graph);
        await Assert.ThrowsAnyAsync<Exception>(async () => await evaluator.PullNodeAsync(node));
        Assert.Equal(NodeStatus.Failed, node.Status);
    }
    [Fact]
    public void Registry_HasAPackBitstringPerUnsignedInt()
    {
        var registry = TestGraphs.NumericRegistry();
        foreach (var id in new[] { "pack.bitstring.uint4", "pack.bitstring.uint8", "pack.bitstring.uint16", "pack.bitstring.uint32", "pack.bitstring.uint64" })
            Assert.True(registry.Contains(id), $"missing {id}");
        Assert.Equal("Bit Pack (bitstring) UInt8", registry["pack.bitstring.uint8"].Name);
        Assert.Equal("Bit Pack", registry["pack.bitstring.uint8"].Group);
        Assert.Equal(typeof(AnyRank<byte>), registry["pack.bitstring.uint8"].Outputs[0].DataType);
    }

    [Fact]
    public void Pattern_InputIsPrefilledWithTheDefault()
    {
        var registry = StandardNodes.Create();
        // The "Bit Pack" (valueIndex:bitWidth) pattern is pre-filled with the explicit default.
        Assert.Equal("7:1|6:1|5:1|4:1|3:1|2:1|1:1|0:1", registry["pack.uint8"].Inputs[0].DefaultValue);
        Assert.Equal(BitPack.DefaultPattern(8), registry["pack.uint8"].Inputs[0].DefaultValue);
        // The "Pack (bitstring)" pattern is pre-filled with its bitstring default.
        Assert.Equal("u1, u1, u1, u1, u1, u1, u1, u1", registry["pack.bitstring.uint8"].Inputs[0].DefaultValue);
        Assert.Equal(BitPack.DefaultBitStringPattern(8), registry["pack.bitstring.uint8"].Inputs[0].DefaultValue);
    }

    [Fact]
    public void ParseBitStringPattern_Fields_Parse()
    {
        var (widths, total) = BitPack.ParseBitStringPattern("u4, u4", 8);
        Assert.Equal(2, widths.Count);
        Assert.Equal(8, total);
        Assert.Equal(4, widths[0]);
        Assert.Equal(4, widths[1]);
    }

    [Fact]
    public void ParseBitStringPattern_SingleField()
    {
        var (widths, total) = BitPack.ParseBitStringPattern("u8", 8);
        Assert.Single(widths);
        Assert.Equal(8, total);
        Assert.Equal(8, widths[0]);
    }

    [Fact]
    public void ParseBitStringPattern_Overflow_Throws()
        => Assert.Throws<ArgumentException>(() => BitPack.ParseBitStringPattern("u8, u8", 8));

    [Fact]
    public void ParseBitStringPattern_Malformed_Throws()
        => Assert.Throws<FormatException>(() => BitPack.ParseBitStringPattern("x4, u4", 8));

    [Fact]
    public void ParseBitStringPattern_Blank_Throws()
        => Assert.Throws<FormatException>(() => BitPack.ParseBitStringPattern("   ", 8));

    [Fact]
    public async Task BitString_Default_PacksTheLsbOfEachValueInOrder()
    {
        // Same as the "Bit Pack" default: value 0, 2 and 7 carry an odd low bit -> bits 0, 2 and 7 -> 1 + 4 + 128 = 133
        Assert.Equal((byte)133, await Pull("pack.bitstring.uint8", null, 1, 0, 1, 0, 0, 0, 0, 1));
    }

    [Fact]
    public async Task BitString_Explicit_Fields()
    {
        // "u4, u4": value 1's low 4 bits in bits 4-7, value 0's low 4 bits in bits 0-3.
        // value0 = 5 (0101), value1 = 3 (0011) -> (3 << 4) | 5 = 53
        Assert.Equal((byte)53, await Pull("pack.bitstring.uint8", "u4, u4", 5, 3));
    }

    [Fact]
    public async Task BitString_MatchesTheIndexWidthEquivalent()
    {
        // "u4, u4" (bitstring) is the same packing as "1:4|0:4" (valueIndex:bitWidth).
        var bitstring = await Pull("pack.bitstring.uint8", "u4, u4", 5, 3);
        var indexWidth = await Pull("pack.uint8", "1:4|0:4", 5, 3);
        Assert.Equal(indexWidth, bitstring);
    }

    [Fact]
    public async Task BitString_BadPattern_FaultsTheNode()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry["pack.bitstring.uint8"].Create());
        node.SetValue("pattern", "x4, u4");
        var source = graph.AddNode(Source("test.value0", 1));
        graph.Connect((OutputPort)source.Outputs.First(p => p.Name == "value"),
                      (InputPort)node.Inputs.First(p => p.Name == "value0"));
        var evaluator = new GraphEvaluator(graph);
        await Assert.ThrowsAnyAsync<Exception>(async () => await evaluator.PullNodeAsync(node));
        Assert.Equal(NodeStatus.Failed, node.Status);
    }
}
