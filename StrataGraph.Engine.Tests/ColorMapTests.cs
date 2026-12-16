using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>The color map types (UInt8/Float32 RGB and RGBA) and the nodes that split/compose their channel maps.</summary>
public class ColorMapTests
{
    [Fact]
    public void FieldAdapters_ExposeShapeAndIndexer()
    {
        var rgb = new Vector3D<float>[2, 2];
        for (int y = 0; y < 2; y++)
            for (int x = 0; x < 2; x++)
                for (int c = 0; c < 3; c++)
                    rgb[y, x][c] = y * 6 + x * 3 + c;
        IPlugField2D<Vector3D<float>> field = new PlugAdapter2D<Vector3D<float>>(rgb);
        Assert.Equal(2, field.Rows);
        Assert.Equal(2, field.Cols);
        Assert.Equal(11f, field[1, 1][2]);
    }

    private static ValueTask<IReadOnlyDictionary<string, object?>> Value(string name, object? value)
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { [name] = value });

    [Fact]
    public async Task Rgb24_SplitThenCompose_RoundTrips()
    {
        byte[] rgb = { 10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120 }; // 2x2
        var data = new Vector3D<byte>[2, 2];
        for (int i = 0; i < 4; i++)
            for (int c = 0; c < 3; c++)
                data[i / 2, i % 2][c] = rgb[i * 3 + c];
        var map = new PlugAdapter2D<Vector3D<byte>>(data);

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(new TestFunctionNodeType("test.rgb24", null,
            new[] { new PortSpec("color", typeof(IPlugField2D<Vector3D<byte>>)) }, (ctx, ct) => Value("color", map)).Create());
        var split = graph.AddNode(registry["split.vector3d[,].uint8[,]"].Create());
        var compose = graph.AddNode(registry["compose.vector3d[,].uint8[,]"].Create());
        graph.Connect(source.Output<IPlugField2D<Vector3D<byte>>>("color"), split.Input<AnyRank<Vector3D<byte>>>("vector"));
        graph.Connect(split.Output<AnyRank<byte>>("x"), compose.Input<AnyRank<byte>>("x"));
        graph.Connect(split.Output<AnyRank<byte>>("y"), compose.Input<AnyRank<byte>>("y"));
        graph.Connect(split.Output<AnyRank<byte>>("z"), compose.Input<AnyRank<byte>>("z"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(split);
        Assert.Equal(10, ((IPlugField2D<byte>)evaluator.TryGetOutput(split, "x")!)[0, 0]); // first pixel's red
        await evaluator.PullNodeAsync(compose);
        var roundTripped = (IPlugField2D<Vector3D<byte>>)evaluator.TryGetOutput(compose, "vector");
        for (int i = 0; i < 4; i++)
            for (int c = 0; c < 3; c++)
                Assert.Equal(rgb[i * 3 + c], roundTripped[i / 2, i % 2][c]);
    }

    [Fact]
    public async Task ScalarVector_SplitThenCompose_RoundTrips()
    {
        // A single (scalar, rank 0) vector splits into scalar channels and composes back — the one-node-serves-
        // every-rank goal. (Previously these nodes were 2D-field-only; rank 0 is new.)
        var color = new Vector3D<byte>((byte)10, (byte)20, (byte)30);
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(new TestFunctionNodeType("test.scalarcolor", null,
            new[] { new PortSpec("color", typeof(Vector3D<byte>)) }, (ctx, ct) => Value("color", color)).Create());
        var split = graph.AddNode(registry["split.vector3d[,].uint8[,]"].Create());
        var compose = graph.AddNode(registry["compose.vector3d[,].uint8[,]"].Create());
        graph.Connect(source.Output<Vector3D<byte>>("color"), split.Input<AnyRank<Vector3D<byte>>>("vector"));
        graph.Connect(split.Output<AnyRank<byte>>("x"), compose.Input<AnyRank<byte>>("x"));
        graph.Connect(split.Output<AnyRank<byte>>("y"), compose.Input<AnyRank<byte>>("y"));
        graph.Connect(split.Output<AnyRank<byte>>("z"), compose.Input<AnyRank<byte>>("z"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(compose);
        var roundTripped = (Vector3D<byte>)evaluator.TryGetOutput(compose, "vector");
        Assert.Equal(color, roundTripped);
    }

    [Fact]
    public async Task Rgba32_SplitThenCompose_RoundTrips()
    {
        byte[] rgba = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 }; // 2x2
        var data = new Vector4D<byte>[2, 2];
        for (int i = 0; i < 4; i++)
            for (int c = 0; c < 4; c++)
                data[i / 2, i % 2][c] = rgba[i * 4 + c];
        var map = new PlugAdapter2D<Vector4D<byte>>(data);

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(new TestFunctionNodeType("test.rgba32", null,
            new[] { new PortSpec("color", typeof(IPlugField2D<Vector4D<byte>>)) }, (ctx, ct) => Value("color", map)).Create());
        var split = graph.AddNode(registry["split.vector4d[,].uint8[,]"].Create());
        var compose = graph.AddNode(registry["compose.vector4d[,].uint8[,]"].Create());
        graph.Connect(source.Output<IPlugField2D<Vector4D<byte>>>("color"), split.Input<AnyRank<Vector4D<byte>>>("vector"));
        graph.Connect(split.Output<AnyRank<byte>>("x"), compose.Input<AnyRank<byte>>("x"));
        graph.Connect(split.Output<AnyRank<byte>>("y"), compose.Input<AnyRank<byte>>("y"));
        graph.Connect(split.Output<AnyRank<byte>>("z"), compose.Input<AnyRank<byte>>("z"));
        graph.Connect(split.Output<AnyRank<byte>>("w"), compose.Input<AnyRank<byte>>("w"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(split);
        Assert.Equal(16, ((IPlugField2D<byte>)evaluator.TryGetOutput(split, "w")!)[1, 1]); // last pixel's alpha
        await evaluator.PullNodeAsync(compose);
        var roundTripped = (IPlugField2D<Vector4D<byte>>)evaluator.TryGetOutput(compose, "vector");
        for (int i = 0; i < 4; i++)
            for (int c = 0; c < 4; c++)
                Assert.Equal(rgba[i * 4 + c], roundTripped[i / 2, i % 2][c]);
    }

    [Fact]
    public async Task RgbF32_SplitThenCompose_RoundTrips()
    {
        float[] rgb = { 0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f, 0.9f, 1.0f, 0.5f, 0.25f }; // 2x2
        var data = new Vector3D<float>[2, 2];
        for (int i = 0; i < 4; i++)
            for (int c = 0; c < 3; c++)
                data[i / 2, i % 2][c] = rgb[i * 3 + c];
        var map = new PlugAdapter2D<Vector3D<float>>(data);

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(new TestFunctionNodeType("test.rgbf32", null,
            new[] { new PortSpec("color", typeof(IPlugField2D<Vector3D<float>>)) }, (ctx, ct) => Value("color", map)).Create());
        var split = graph.AddNode(registry["split.vector3d[,].float32[,]"].Create());
        var compose = graph.AddNode(registry["compose.vector3d[,].float32[,]"].Create());
        graph.Connect(source.Output<IPlugField2D<Vector3D<float>>>("color"), split.Input<AnyRank<Vector3D<float>>>("vector"));
        graph.Connect(split.Output<AnyRank<float>>("x"), compose.Input<AnyRank<float>>("x"));
        graph.Connect(split.Output<AnyRank<float>>("y"), compose.Input<AnyRank<float>>("y"));
        graph.Connect(split.Output<AnyRank<float>>("z"), compose.Input<AnyRank<float>>("z"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(split);
        Assert.Equal(0.6f, ((IPlugField2D<float>)evaluator.TryGetOutput(split, "z")!)[0, 1]); // first row, second pixel
        await evaluator.PullNodeAsync(compose);
        var roundTripped = (IPlugField2D<Vector3D<float>>)evaluator.TryGetOutput(compose, "vector");
        for (int i = 0; i < 4; i++)
            for (int c = 0; c < 3; c++)
                Assert.Equal(rgb[i * 3 + c], roundTripped[i / 2, i % 2][c]);
    }

    [Fact]
    public async Task RgbaF32_SplitThenCompose_RoundTrips()
    {
        float[] rgba = { 0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f, 0.9f, 0.8f, 0.7f, 0.6f, 0.5f, 0.4f, 0.3f, 0.2f }; // 2x2
        var data = new Vector4D<float>[2, 2];
        for (int i = 0; i < 4; i++)
            for (int c = 0; c < 4; c++)
                data[i / 2, i % 2][c] = rgba[i * 4 + c];
        var map = new PlugAdapter2D<Vector4D<float>>(data);

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(new TestFunctionNodeType("test.rgbaF32", null,
            new[] { new PortSpec("color", typeof(IPlugField2D<Vector4D<float>>)) }, (ctx, ct) => Value("color", map)).Create());
        var split = graph.AddNode(registry["split.vector4d[,].float32[,]"].Create());
        var compose = graph.AddNode(registry["compose.vector4d[,].float32[,]"].Create());
        graph.Connect(source.Output<IPlugField2D<Vector4D<float>>>("color"), split.Input<AnyRank<Vector4D<float>>>("vector"));
        graph.Connect(split.Output<AnyRank<float>>("x"), compose.Input<AnyRank<float>>("x"));
        graph.Connect(split.Output<AnyRank<float>>("y"), compose.Input<AnyRank<float>>("y"));
        graph.Connect(split.Output<AnyRank<float>>("z"), compose.Input<AnyRank<float>>("z"));
        graph.Connect(split.Output<AnyRank<float>>("w"), compose.Input<AnyRank<float>>("w"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(compose);
        var roundTripped = (IPlugField2D<Vector4D<float>>)evaluator.TryGetOutput(compose, "vector");
        for (int i = 0; i < 4; i++)
            for (int c = 0; c < 4; c++)
                Assert.Equal(rgba[i * 4 + c], roundTripped[i / 2, i % 2][c]);
    }

    [Fact]
    public async Task Compose_MismatchedChannelSizes_Fails()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var red = graph.AddNode(new TestFunctionNodeType("test.red", null,
            new[] { new PortSpec("r", typeof(byte[,])) }, (ctx, ct) => Value("r", new byte[2, 2])).Create());
        var green = graph.AddNode(new TestFunctionNodeType("test.green", null,
            new[] { new PortSpec("g", typeof(byte[,])) }, (ctx, ct) => Value("g", new byte[2, 3])).Create());
        var blue = graph.AddNode(new TestFunctionNodeType("test.blue", null,
            new[] { new PortSpec("b", typeof(byte[,])) }, (ctx, ct) => Value("b", new byte[2, 3])).Create());
        var compose = graph.AddNode(registry["compose.vector3d[,].uint8[,]"].Create());
        graph.Connect(red.Output<byte[,]>("r"), compose.Input<AnyRank<byte>>("x"));
        graph.Connect(green.Output<byte[,]>("g"), compose.Input<AnyRank<byte>>("y"));
        graph.Connect(blue.Output<byte[,]>("b"), compose.Input<AnyRank<byte>>("z"));

        var evaluator = new GraphEvaluator(graph);
        await Assert.ThrowsAsync<NodeConfigurationException>(async () => await evaluator.PullNodeAsync(compose));
    }

    [Fact]
    public async Task Split_NullInput_EmitsNullChannels_WithoutThrowing()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(new TestFunctionNodeType("test.nullcolor", null,
            new[] { new PortSpec("color", typeof(IPlugField2D<Vector3D<float>>)) }, (ctx, ct) => Value("color", null)).Create());
        var split = graph.AddNode(registry["split.vector3d[,].float32[,]"].Create());
        graph.Connect(source.Output<IPlugField2D<Vector3D<float>>>("color"), split.Input<AnyRank<Vector3D<float>>>("vector"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(split);
        Assert.Null(evaluator.TryGetOutput(split, "x"));
        Assert.Null(evaluator.TryGetOutput(split, "y"));
        Assert.Null(evaluator.TryGetOutput(split, "z"));
    }

    [Fact]
    public void Color_Names()
    {
        var registry = StandardNodes.Create();
        Assert.Equal("Decompose Vector3D<UInt8>", registry["split.vector3d[,].uint8[,]"].Name);
        Assert.Equal("Compose Vector3D<UInt8>", registry["compose.vector3d[,].uint8[,]"].Name);
        Assert.Equal("Decompose Vector4D<UInt8>", registry["split.vector4d[,].uint8[,]"].Name);
        Assert.Equal("Compose Vector4D<UInt8>", registry["compose.vector4d[,].uint8[,]"].Name);
        Assert.Equal("Decompose Vector3D<Float32>", registry["split.vector3d[,].float32[,]"].Name);
        Assert.Equal("Compose Vector3D<Float32>", registry["compose.vector3d[,].float32[,]"].Name);
        Assert.Equal("Decompose Vector4D<Float32>", registry["split.vector4d[,].float32[,]"].Name);
        Assert.Equal("Compose Vector4D<Float32>", registry["compose.vector4d[,].float32[,]"].Name);
    }
}