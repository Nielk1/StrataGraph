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
    public void MapRecords_ValidatePayloadLength()
    {
        Assert.Throws<ArgumentException>(() => new Vector3D<float>(2, 2, new float[5]));
        Assert.Throws<ArgumentException>(() => new Vector4D<byte>(2, 2, new byte[7]));
        Assert.Throws<ArgumentException>(() => new Vector4D<float>(2, 2, new float[9]));
        Assert.Throws<ArgumentException>(() => new Vector3D<byte>(2, 2, new byte[5]));

        Assert.Equal(12, new Vector3D<float>(2, 2, new float[12]).Data.Length);
        Assert.Equal(16, new Vector4D<byte>(2, 2, new byte[16]).Data.Length);
        Assert.Equal(16, new Vector4D<float>(2, 2, new float[16]).Data.Length);
    }

    private static ValueTask<IReadOnlyDictionary<string, object?>> Value(string name, object? value)
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { [name] = value });

    [Fact]
    public async Task Rgb24_SplitThenCompose_RoundTrips()
    {
        byte[] rgb = { 10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120 }; // 2x2
        var map = new Vector3D<byte>(2, 2, rgb);

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(new TestFunctionNodeType("test.rgb24", null,
            new[] { new PortSpec("color", typeof(Vector3D<byte>)) }, (ctx, ct) => Value("color", map)).Create());
        var split = graph.AddNode(registry["split.vector3d[,.].uint8[,]"].Create());
        var compose = graph.AddNode(registry["compose.vector3d[,.].uint8[,]"].Create());
        graph.Connect(source.Output<Vector3D<byte>>("color"), split.Input<Vector3D<byte>>("vector"));
        graph.Connect(split.Output<byte[,]>("x"), compose.Input<byte[,]>("x"));
        graph.Connect(split.Output<byte[,]>("y"), compose.Input<byte[,]>("y"));
        graph.Connect(split.Output<byte[,]>("z"), compose.Input<byte[,]>("z"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(split);
        Assert.Equal(10, ((byte[,])evaluator.TryGetOutput(split, "x")!)[0, 0]); // first pixel's red
        var roundTripped = (Vector3D<byte>)await evaluator.PullAsync<Vector3D<byte>>(compose.Output<Vector3D<byte>>("vector"));
        Assert.Equal(rgb, roundTripped.Data);
    }

    [Fact]
    public async Task Rgba32_SplitThenCompose_RoundTrips()
    {
        byte[] rgba = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 }; // 2x2
        var map = new Vector4D<byte>(2, 2, rgba);

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(new TestFunctionNodeType("test.rgba32", null,
            new[] { new PortSpec("color", typeof(Vector4D<byte>)) }, (ctx, ct) => Value("color", map)).Create());
        var split = graph.AddNode(registry["split.vector4d[,.].uint8[,]"].Create());
        var compose = graph.AddNode(registry["compose.vector4d[,.].uint8[,]"].Create());
        graph.Connect(source.Output<Vector4D<byte>>("color"), split.Input<Vector4D<byte>>("vector"));
        graph.Connect(split.Output<byte[,]>("x"), compose.Input<byte[,]>("x"));
        graph.Connect(split.Output<byte[,]>("y"), compose.Input<byte[,]>("y"));
        graph.Connect(split.Output<byte[,]>("z"), compose.Input<byte[,]>("z"));
        graph.Connect(split.Output<byte[,]>("w"), compose.Input<byte[,]>("w"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(split);
        Assert.Equal(16, ((byte[,])evaluator.TryGetOutput(split, "w")!)[1, 1]); // last pixel's alpha
        var roundTripped = (Vector4D<byte>)await evaluator.PullAsync<Vector4D<byte>>(compose.Output<Vector4D<byte>>("vector"));
        Assert.Equal(rgba, roundTripped.Data);
    }

    [Fact]
    public async Task RgbF32_SplitThenCompose_RoundTrips()
    {
        float[] rgb = { 0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f, 0.9f, 1.0f, 0.5f, 0.25f }; // 2x2
        var map = new Vector3D<float>(2, 2, rgb);

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(new TestFunctionNodeType("test.rgbf32", null,
            new[] { new PortSpec("color", typeof(Vector3D<float>)) }, (ctx, ct) => Value("color", map)).Create());
        var split = graph.AddNode(registry["split.vector3d[,.].float32[,]"].Create());
        var compose = graph.AddNode(registry["compose.vector3d[,.].float32[,]"].Create());
        graph.Connect(source.Output<Vector3D<float>>("color"), split.Input<Vector3D<float>>("vector"));
        graph.Connect(split.Output<float[,]>("x"), compose.Input<float[,]>("x"));
        graph.Connect(split.Output<float[,]>("y"), compose.Input<float[,]>("y"));
        graph.Connect(split.Output<float[,]>("z"), compose.Input<float[,]>("z"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(split);
        Assert.Equal(0.6f, ((float[,])evaluator.TryGetOutput(split, "z")!)[0, 1]); // first row, second pixel
        var roundTripped = (Vector3D<float>)await evaluator.PullAsync<Vector3D<float>>(compose.Output<Vector3D<float>>("vector"));
        Assert.Equal(rgb, roundTripped.Data);
    }

    [Fact]
    public async Task RgbaF32_SplitThenCompose_RoundTrips()
    {
        float[] rgba = { 0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f, 0.9f, 0.8f, 0.7f, 0.6f, 0.5f, 0.4f, 0.3f, 0.2f }; // 2x2
        var map = new Vector4D<float>(2, 2, rgba);

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(new TestFunctionNodeType("test.rgbaF32", null,
            new[] { new PortSpec("color", typeof(Vector4D<float>)) }, (ctx, ct) => Value("color", map)).Create());
        var split = graph.AddNode(registry["split.vector4d[,.].float32[,]"].Create());
        var compose = graph.AddNode(registry["compose.vector4d[,.].float32[,]"].Create());
        graph.Connect(source.Output<Vector4D<float>>("color"), split.Input<Vector4D<float>>("vector"));
        graph.Connect(split.Output<float[,]>("x"), compose.Input<float[,]>("x"));
        graph.Connect(split.Output<float[,]>("y"), compose.Input<float[,]>("y"));
        graph.Connect(split.Output<float[,]>("z"), compose.Input<float[,]>("z"));
        graph.Connect(split.Output<float[,]>("w"), compose.Input<float[,]>("w"));

        var roundTripped = (Vector4D<float>)await new GraphEvaluator(graph).PullAsync<Vector4D<float>>(compose.Output<Vector4D<float>>("vector"));
        Assert.Equal(rgba, roundTripped.Data);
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
        var compose = graph.AddNode(registry["compose.vector3d[,.].uint8[,]"].Create());
        graph.Connect(red.Output<byte[,]>("r"), compose.Input<byte[,]>("x"));
        graph.Connect(green.Output<byte[,]>("g"), compose.Input<byte[,]>("y"));
        graph.Connect(blue.Output<byte[,]>("b"), compose.Input<byte[,]>("z"));

        var evaluator = new GraphEvaluator(graph);
        await Assert.ThrowsAsync<NodeConfigurationException>(async () => await evaluator.PullNodeAsync(compose));
    }

    [Fact]
    public async Task Split_NullInput_EmitsNullChannels_WithoutThrowing()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(new TestFunctionNodeType("test.nullcolor", null,
            new[] { new PortSpec("color", typeof(Vector3D<float>)) }, (ctx, ct) => Value("color", null)).Create());
        var split = graph.AddNode(registry["split.vector3d[,.].float32[,]"].Create());
        graph.Connect(source.Output<Vector3D<float>>("color"), split.Input<Vector3D<float>>("vector"));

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
        Assert.Equal("Split Vector3D<UInt8>", registry["split.vector3d[,.].uint8[,]"].Name);
        Assert.Equal("Compose Vector3D<UInt8>", registry["compose.vector3d[,.].uint8[,]"].Name);
        Assert.Equal("Split Vector4D<UInt8>", registry["split.vector4d[,.].uint8[,]"].Name);
        Assert.Equal("Compose Vector4D<UInt8>", registry["compose.vector4d[,.].uint8[,]"].Name);
        Assert.Equal("Split Vector3D<Float32>", registry["split.vector3d[,.].float32[,]"].Name);
        Assert.Equal("Compose Vector3D<Float32>", registry["compose.vector3d[,.].float32[,]"].Name);
        Assert.Equal("Split Vector4D<Float32>", registry["split.vector4d[,.].float32[,]"].Name);
        Assert.Equal("Compose Vector4D<Float32>", registry["compose.vector4d[,.].float32[,]"].Name);
    }
}