using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes.Battlezone;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests.Battlezone;

[Trait("Category", "Battlezone")]
public sealed class ZoneLayoutTests
{
    private static (Node Node, GraphEvaluator Evaluator) Setup(NodeType type)
    {
        var graph = new Graph();
        return (graph.AddNode(type.Create()), new GraphEvaluator(graph));
    }

    [Fact]
    public async Task UnstackAndFlipReadDirectlyAcrossBothZoneBoundaries()
    {
        var (node, eval) = Setup(new LightUnstackNodeType());
        var data = new byte[6, 3, 3];
        node.SetValue("stack", data);
        node.SetValue("zoneCols", 3);
        node.SetValue("zoneRows", 2);
        node.SetValue("flipY", true);
        var view = await eval.PullAsync(node.Output<IPlugField2D<byte>>("grid"));
        Assert.NotNull(view);
        // Fill the source after evaluation to detect an eager copy at either boundary.
        for (int z = 0; z < 6; z++)
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 3; x++)
                    data[z, y, x] = (byte)(z * 9 + y * 3 + x);
        for (int y = 0; y < 6; y++)
            for (int x = 0; x < 9; x++)
                Assert.Equal(data[(5 - y) / 3 * 3 + x / 3, (5 - y) % 3, x % 3], view[y, x]);
        Assert.Throws<IndexOutOfRangeException>(() => view[5, 9]);
        var copy = (byte[,])ValueConvert.Change(view, typeof(byte[,]))!;
        copy[0, 0] = 255;
        Assert.Equal((byte)33, view[0, 0]);
    }

    private sealed class ShapeOnly : IPlugField3D<ushort>
    {
        public int D0 => 6;
        public int D1 => 128;
        public int D2 => 128;
        public ushort this[int z, int y, int x] => throw new InvalidOperationException("TRN must bypass scoring.");
    }

    [Fact]
    public async Task CompleteBoundsNeverReadSamples()
    {
        var (node, eval) = Setup(new ZoneHeuristicNodeType());
        node.SetValue("hgt", new ShapeOnly());
        node.SetValue("width", 1280);
        node.SetValue("depth", 7680);
        Assert.Equal(6, await eval.PullAsync(node.Output<int>("zoneRows")));
        Assert.Equal("TRN", eval.TryGetOutput(node, "source"));
    }

    [Fact]
    public async Task FlatOrFlagOnlyDataIsAmbiguousUntilAnotherLayerDistinguishesTheGrid()
    {
        var (node, eval) = Setup(new ZoneHeuristicNodeType());
        var hgt = new ushort[6, 4, 4];
        for (int z = 0; z < 6; z++)
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++)
                    hgt[z, y, x] = (ushort)((z * 4 + y) << 12);
        node.SetValue("hgt", hgt);
        node.SetValue("mat", new MatCell[6, 2, 2]);
        await eval.PullNodeAsync(node);
        Assert.Equal("ambiguous", eval.TryGetOutput(node, "source"));
        Assert.Equal(0d, eval.TryGetOutput(node, "score"));
        Assert.Equal(3, eval.TryGetOutput(node, "zoneCols"));
        var light = new byte[6, 4, 4];
        for (int z = 0; z < 6; z++)
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++)
                    light[z, y, x] = (byte)(z * 4 + y);
        node.SetValue("lgt", light);
        await eval.PullNodeAsync(node);
        Assert.Equal(1, eval.TryGetOutput(node, "zoneCols"));
        Assert.Equal("heuristic", eval.TryGetOutput(node, "source"));
    }

    [Fact]
    public async Task TwoLayersCanOverruleAnOppositeHighMagnitudeGradient()
    {
        var (node, eval) = Setup(new ZoneHeuristicNodeType());
        var hgt = new ushort[2, 4, 4];
        var lgt = new byte[2, 4, 4];
        var mat = new MatCell[2, 4, 4];
        for (int z = 0; z < 2; z++)
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++)
                {
                    hgt[z, y, x] = (ushort)(500 * (z * 4 + x)); // west to east
                    lgt[z, y, x] = (byte)(z * 4 + y);          // south to north
                    mat[z, y, x] = new MatCell((ushort)((z * 4 + y + 2) / 4 * 0x1100));
                }
        node.SetValue("hgt", hgt);
        node.SetValue("lgt", lgt);
        node.SetValue("mat", mat);
        Assert.Equal(2, await eval.PullAsync(node.Output<int>("zoneRows")));
        Assert.Equal("heuristic", eval.TryGetOutput(node, "source"));
    }

    private sealed class Pipe(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamImportKeepsFirstByteAndCallerOwnership(bool pipe)
    {
        var data = new byte[32768];
        data[0] = 0x34;
        data[1] = 0x12;
        using var stream = pipe ? new Pipe(data) : new MemoryStream(data);
        var (node, eval) = Setup(new HgtImportNodeType());
        node.SetValue("stream", new StreamValue(stream));
        var result = await eval.PullAsync(node.Output<IPlugField3D<ushort>>("stack"));
        Assert.Equal((ushort)0x1234, result![0, 0, 0]);
        Assert.True(stream.CanRead);
    }

    [Theory]
    [InlineData(0, 1, 2)]
    [InlineData(3, 1280, 2560)]
    [InlineData(3, -1280, 0)]
    [InlineData(3, 1281, 0)]
    [InlineData(3, 0, 5120)]
    public async Task InvalidBoundsOrZoneCountsFailBeforeScoring(int count, int width, int depth)
    {
        var (node, eval) = Setup(new ZoneHeuristicNodeType());
        node.SetValue("lgt", new byte[count, 2, 2]);
        node.SetValue("width", width);
        node.SetValue("depth", depth);
        await Assert.ThrowsAsync<NodeConfigurationException>(async () => await eval.PullNodeAsync(node));
    }

    [Fact]
    public async Task ContradictoryLayersFailEvenWithTrn()
    {
        var (node, eval) = Setup(new ZoneHeuristicNodeType());
        node.SetValue("hgt", new ShapeOnly());
        node.SetValue("mat", new MatCell[5, 64, 64]);
        node.SetValue("width", 3840);
        var error = await Assert.ThrowsAsync<NodeConfigurationException>(async () => await eval.PullNodeAsync(node));
        Assert.Contains("mat", error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(32767)]
    [InlineData(32769)]
    public async Task FileMustContainWholeZones(int length)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, new byte[length]);
            var (node, eval) = Setup(new HgtImportNodeType());
            node.SetValue("path", path);
            await Assert.ThrowsAsync<NodeConfigurationException>(async () => await eval.PullNodeAsync(node));
        }
        finally { File.Delete(path); }
    }
}
