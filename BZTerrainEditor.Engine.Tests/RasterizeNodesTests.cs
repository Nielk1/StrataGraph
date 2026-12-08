using BZTerrainEditor.Engine.Core;
using BZTerrainEditor.Engine.Evaluation;
using BZTerrainEditor.Engine.Nodes;
using BZTerrainEditor.Engine.Types;
using Xunit;

namespace BZTerrainEditor.Engine.Tests;

/// <summary>The rasterizer family: one per countable element type, the 3-channel RGB rasterizer, and the image decomposer.</summary>
public class RasterizeNodesTests
{
    /// <summary>A source node emitting a fixed 2D array on its "value" output.</summary>
    private static Node Source2D<T>(string id, T[,] data)
        => new TestFunctionNodeType(id, null,
            new[] { new PortSpec("value", typeof(T[,])) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = data })).Create();

    /// <summary>A source node with an ImageMap8 "image" output.</summary>
    private static Node ImageSource(string id, ImageMap8? image)
        => new TestFunctionNodeType(id, null,
            new[] { new PortSpec("image", typeof(ImageMap8)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["image"] = image })).Create();

    private static async Task<ImageMap8> RenderAsync<T>(string rasterizeId, T[,] data)
    {
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var source = graph.AddNode(Source2D<T>("test.ras-src", data));
        var rasterize = graph.AddNode(registry[rasterizeId].Create());
        graph.Connect(source.Output<T[,]>("value"), rasterize.Input<T[,]>("value"));
        return await new GraphEvaluator(graph).PullAsync<ImageMap8>(rasterize.Output<ImageMap8>("image"));
    }

    private static Graph Rgb24Graph<T>(T[,] r, T[,] g, T[,] b, out Node rasterize) where T : struct
    {
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var shortName = StandardNodes.RasterizeShortName(typeof(T)) ?? throw new InvalidOperationException("not a rasterizable type");
        rasterize = graph.AddNode(registry[$"rasterize.rgb24.{shortName}"].Create());
        graph.Connect(graph.AddNode(Source2D<T>($"test.rgb24-r-{shortName}", r)).Output<T[,]>("value"), rasterize.Input<T[,]>("r"));
        graph.Connect(graph.AddNode(Source2D<T>($"test.rgb24-g-{shortName}", g)).Output<T[,]>("value"), rasterize.Input<T[,]>("g"));
        graph.Connect(graph.AddNode(Source2D<T>($"test.rgb24-b-{shortName}", b)).Output<T[,]>("value"), rasterize.Input<T[,]>("b"));
        return graph;
    }

    private static Graph Rgba32Graph<T>(T[,] r, T[,] g, T[,] b, T[,] a, out Node rasterize) where T : struct
    {
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var shortName = StandardNodes.RasterizeShortName(typeof(T)) ?? throw new InvalidOperationException("not a rasterizable type");
        rasterize = graph.AddNode(registry[$"rasterize.rgba32.{shortName}"].Create());
        graph.Connect(graph.AddNode(Source2D<T>($"test.rgba32-r-{shortName}", r)).Output<T[,]>("value"), rasterize.Input<T[,]>("r"));
        graph.Connect(graph.AddNode(Source2D<T>($"test.rgba32-g-{shortName}", g)).Output<T[,]>("value"), rasterize.Input<T[,]>("g"));
        graph.Connect(graph.AddNode(Source2D<T>($"test.rgba32-b-{shortName}", b)).Output<T[,]>("value"), rasterize.Input<T[,]>("b"));
        graph.Connect(graph.AddNode(Source2D<T>($"test.rgba32-a-{shortName}", a)).Output<T[,]>("value"), rasterize.Input<T[,]>("a"));
        return graph;
    }

    [Fact]
    public void Rgb24_NamesAndDefaults_PerType()
    {
        var registry = StandardNodes.Create();
        Assert.Equal("Rasterize RGB24 (Float32)", registry["rasterize.rgb24.float32"].Name);
        Assert.Equal("Rasterize RGB24 (Float64)", registry["rasterize.rgb24.float64"].Name);
        Assert.Equal("Rasterize RGB24 (UInt8)", registry["rasterize.rgb24.uint8"].Name);
        Assert.Equal("Rasterize RGBA32 (Float32)", registry["rasterize.rgba32.float32"].Name);
        Assert.Equal("Rasterize RGBA32 (UInt8)", registry["rasterize.rgba32.uint8"].Name);

        // Decimal types default to the 0..1 display range.
        Assert.Equal(0f, registry["rasterize.rgb24.float32"].Inputs.Single(p => p.Name == "min").DefaultValue);
        Assert.Equal(1f, registry["rasterize.rgb24.float32"].Inputs.Single(p => p.Name == "max").DefaultValue);
        Assert.Equal(0.0, registry["rasterize.rgb24.float64"].Inputs.Single(p => p.Name == "min").DefaultValue);
        Assert.Equal(1.0, registry["rasterize.rgb24.float64"].Inputs.Single(p => p.Name == "max").DefaultValue);
        // Integer types default to their minimum/maximum possible values.
        Assert.Equal((byte)0, registry["rasterize.rgb24.uint8"].Inputs.Single(p => p.Name == "min").DefaultValue);
        Assert.Equal((byte)255, registry["rasterize.rgb24.uint8"].Inputs.Single(p => p.Name == "max").DefaultValue);
        Assert.Equal(new UInt4(0), registry["rasterize.rgb24.uint4"].Inputs.Single(p => p.Name == "min").DefaultValue);
        Assert.Equal(new UInt4(15), registry["rasterize.rgb24.uint4"].Inputs.Single(p => p.Name == "max").DefaultValue);
        Assert.Equal(short.MinValue, registry["rasterize.rgb24.int16"].Inputs.Single(p => p.Name == "min").DefaultValue);
        Assert.Equal(short.MaxValue, registry["rasterize.rgb24.int16"].Inputs.Single(p => p.Name == "max").DefaultValue);
    }

    [Fact]
    public void EveryCountableType_HasARasterizerWithTypedPorts()
    {
        var registry = StandardNodes.Create();
        var cases = new (string Id, Type Element)[]
        {
            ("rasterize.int8", typeof(sbyte)), ("rasterize.int16", typeof(short)), ("rasterize.int32", typeof(int)),
            ("rasterize.uint8", typeof(byte)), ("rasterize.uint32", typeof(uint)), ("rasterize.uint4", typeof(UInt4)),
            ("rasterize.float32", typeof(float)), ("rasterize.float64", typeof(double)),
        };
        foreach (var (id, element) in cases)
        {
            Assert.True(registry.Contains(id), $"missing {id}");
            var inputs = registry[id].Inputs;
            Assert.Equal(element.MakeArrayType(2), inputs.Single(p => p.Name == "value").DataType);
            Assert.Equal(element, inputs.Single(p => p.Name == "min").DataType);
            Assert.Equal(element, inputs.Single(p => p.Name == "max").DataType);
            Assert.Equal(typeof(ImageMap8), registry[id].Outputs.Single(o => o.Name == "image").DataType);
        }
    }

    [Fact]
    public async Task AllEightTypes_RenderMinMaxToBlackWhite()
    {
        async Task Check<T>(string id, T[,] data)
        {
            var image = await RenderAsync(id, data);
            Assert.Equal("gray8", image.Format);
            Assert.Equal(0, image.Pixels[0]);            // min -> black
            Assert.InRange(image.Pixels[1], 127, 128);   // mid -> ~half
            Assert.Equal(255, image.Pixels[2]);           // max -> white
        }
        await Check("rasterize.int8", new sbyte[,] { { 0, 1, 2 } });
        await Check("rasterize.int16", new short[,] { { 0, 1000, 2000 } });
        await Check("rasterize.int32", new int[,] { { 0, 1_000_000, 2_000_000 } });
        await Check("rasterize.uint8", new byte[,] { { 0, 128, 255 } });
        await Check("rasterize.uint32", new uint[,] { { 0, 1_000_000, 2_000_000 } });
        await Check("rasterize.uint4", new UInt4[,] { { new UInt4(0), new UInt4(7), new UInt4(14) } });
        await Check("rasterize.float32", new float[,] { { 0f, 1f, 2f } });
        await Check("rasterize.float64", new double[,] { { 0, 1, 2 } });
    }

    [Fact]
    public async Task Rgb24_Uint8_ThreeByteChannels_ProducesExactPixels()
    {
        // min/max at the full byte range = auto; the data spans 0..255, so channels pass through untouched.
        var graph = Rgb24Graph<byte>(new byte[,] { { 255, 0 } }, new byte[,] { { 10, 20 } }, new byte[,] { { 1, 2 } }, out var rasterize);
        rasterize.SetValue("min", (byte)0);
        rasterize.SetValue("max", (byte)255);
        var image = await new GraphEvaluator(graph).PullAsync<ImageMap8>(rasterize.Output<ImageMap8>("image"));
        Assert.Equal("rgb24", image.Format);
        Assert.Equal(new byte[] { 255, 10, 1, 0, 20, 2 }, image.Pixels);
    }

    [Fact]
    public async Task Rgb24_Float32_DefaultRangeIsZeroToOne_ClampsOutOfRange()
    {
        // min/max left at their defaults (0/1): out-of-range values clamp to black/white —
        // floats do NOT auto-scale to their data range by default.
        var graph = Rgb24Graph<float>(
            new float[,] { { -1f, 0f, 0.5f, 2f } },
            new float[,] { { 0f, 0.25f, 0.75f, 1f } },
            new float[,] { { 0f, 0.5f, 0.5f, 0f } },
            out var rasterize);
        var image = await new GraphEvaluator(graph).PullAsync<ImageMap8>(rasterize.Output<ImageMap8>("image"));
        Assert.Equal("rgb24", image.Format);
        // pixels: [r0,g0,b0, r1,g1,b1, r2,g2,b2, r3,g3,b3]
        Assert.Equal(0, image.Pixels[0]);     // r[0] = -1 clamps to black
        Assert.Equal(255, image.Pixels[9]);   // r[3] = 2 clamps to white
        Assert.Equal(63, image.Pixels[4]);    // g[1] = 0.25
        Assert.Equal(255, image.Pixels[10]);  // g[3] = 1
        Assert.Equal(127, image.Pixels[5]);   // b[1] = 0.5
    }

    [Fact]
    public async Task Rgb24_Uint8_AutoRange_SpansEveryChannel()
    {
        // Left at their defaults (the type's own 0/255) = auto: the shared range spans all three
        // channels, so narrow channels keep their absolute values.
        var graph = Rgb24Graph<byte>(
            new byte[,] { { 0, 255 } },
            new byte[,] { { 127, 128 } },
            new byte[,] { { 10, 20 } },
            out var rasterize);
        var image = await new GraphEvaluator(graph).PullAsync<ImageMap8>(rasterize.Output<ImageMap8>("image"));
        Assert.Equal(127, image.Pixels[1]);  // green 127/255
        Assert.Equal(10, image.Pixels[2]);   // blue stays 10
        Assert.Equal(20, image.Pixels[5]);   // blue stays 20
    }

    [Fact]
    public async Task Rgb24_Uint8_SharedMinMaxClampsOutOfRangeValues()
    {
        var channel = new byte[,] { { 0, 5, 10, 20 } };
        var graph = Rgb24Graph<byte>(channel, channel, channel, out var rasterize);
        rasterize.SetValue("min", (byte)0);
        rasterize.SetValue("max", (byte)10);
        var image = await new GraphEvaluator(graph).PullAsync<ImageMap8>(rasterize.Output<ImageMap8>("image"));
        Assert.Equal(new byte[] { 0, 0, 0, 127, 127, 127, 255, 255, 255, 255, 255, 255 }, image.Pixels);
    }

    [Fact]
    public async Task Rgb24_MissingChannel_IsNulled()
    {
        // Leave the green channel unconnected: the node has no data for it, so it emits a null image.
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var rasterize = graph.AddNode(registry["rasterize.rgb24.uint8"].Create());
        graph.Connect(graph.AddNode(Source2D<byte>("test.ras-r", new byte[,] { { 1, 2 } })).Output<byte[,]>("value"), rasterize.Input<byte[,]>("r"));
        graph.Connect(graph.AddNode(Source2D<byte>("test.ras-b", new byte[,] { { 3, 4 } })).Output<byte[,]>("value"), rasterize.Input<byte[,]>("b"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(rasterize);
        Assert.Null(evaluator.TryGetOutput(rasterize, "image"));
        Assert.Equal(NodeStatus.Nulled, rasterize.Status);
    }

    [Fact]
    public void Rgb24_WrongElementType_CannotBeConnected()
    {
        // The channels are strictly typed (byte), so a different element type is rejected at
        // connect time rather than leaking through as a runtime fault.
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var rasterize = graph.AddNode(registry["rasterize.rgb24.uint8"].Create());
        var wrongType = graph.AddNode(Source2D<int>("test.ras-wrong", new int[,] { { 1, 2 } }));
        var ex = Record.Exception(() => graph.Connect(wrongType.Output<int[,]>("value"), rasterize.Input<byte[,]>("r")));
        Assert.IsType<TypeMismatchException>(ex);
    }

    [Fact]
    public async Task Rgb24_MismatchedChannelSizes_Fails()
    {
        var graph = Rgb24Graph<byte>(new byte[,] { { 1, 2 } }, new byte[,] { { 1 } }, new byte[,] { { 1 } }, out var rasterize);
        var ex = await Record.ExceptionAsync(async () => await new GraphEvaluator(graph).PullNodeAsync(rasterize));
        Assert.Equal(NodeStatus.Nulled, rasterize.Status);
        Assert.Contains("same size", Assert.IsType<NodeConfigurationException>(ex).Message);
    }

    [Fact]
    public async Task Rgba32_Uint8_FourByteChannels_ProducesExactPixels()
    {
        // min/max at the full byte range = auto; the data spans 0..255, so channels pass through untouched.
        var graph = Rgba32Graph<byte>(
            new byte[,] { { 255, 0 } },
            new byte[,] { { 10, 20 } },
            new byte[,] { { 1, 2 } },
            new byte[,] { { 128, 64 } },
            out var rasterize);
        rasterize.SetValue("min", (byte)0);
        rasterize.SetValue("max", (byte)255);
        var image = await new GraphEvaluator(graph).PullAsync<ImageMap8>(rasterize.Output<ImageMap8>("image"));
        Assert.Equal("rgba32", image.Format);
        Assert.Equal(new byte[] { 255, 10, 1, 128, 0, 20, 2, 64 }, image.Pixels);
    }

    [Fact]
    public async Task Rgba32_MissingChannel_IsNulled()
    {
        // Leave the alpha channel unconnected: the node has no data for it, so it emits a null image.
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var rasterize = graph.AddNode(registry["rasterize.rgba32.uint8"].Create());
        graph.Connect(graph.AddNode(Source2D<byte>("test.rgba-r", new byte[,] { { 1 } })).Output<byte[,]>("value"), rasterize.Input<byte[,]>("r"));
        graph.Connect(graph.AddNode(Source2D<byte>("test.rgba-g", new byte[,] { { 1 } })).Output<byte[,]>("value"), rasterize.Input<byte[,]>("g"));
        graph.Connect(graph.AddNode(Source2D<byte>("test.rgba-b", new byte[,] { { 1 } })).Output<byte[,]>("value"), rasterize.Input<byte[,]>("b"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(rasterize);
        Assert.Null(evaluator.TryGetOutput(rasterize, "image"));
        Assert.Equal(NodeStatus.Nulled, rasterize.Status);
    }

    [Fact]
    public async Task Rgba32_SplitThenRasterize_RoundTrips()
    {
        // ColorMapRgba32 -> Split UInt8 RGBA -> Rasterize RGBA32 (UInt8) returns the original bytes
        // (the data spans 0..255, so the auto range is the full byte range: values pass through).
        byte[] rgba = { 0, 255, 128, 64, 200, 33, 77, 12, 42, 91, 150, 255, 10, 20, 30, 0 }; // 2x2
        var map = new ColorMapRgba32(2, 2, rgba);
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var source = graph.AddNode(new TestFunctionNodeType("test.rgba-src", null,
            new[] { new PortSpec("color", typeof(ColorMapRgba32)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["color"] = map })).Create());
        var split = graph.AddNode(registry["color.split.rgba32"].Create());
        var rasterize = graph.AddNode(registry["rasterize.rgba32.uint8"].Create());
        graph.Connect(source.Output<ColorMapRgba32>("color"), split.Input<ColorMapRgba32>("color"));
        graph.Connect(split.Output<byte[,]>("r"), rasterize.Input<byte[,]>("r"));
        graph.Connect(split.Output<byte[,]>("g"), rasterize.Input<byte[,]>("g"));
        graph.Connect(split.Output<byte[,]>("b"), rasterize.Input<byte[,]>("b"));
        graph.Connect(split.Output<byte[,]>("a"), rasterize.Input<byte[,]>("a"));
        var image = await new GraphEvaluator(graph).PullAsync<ImageMap8>(rasterize.Output<ImageMap8>("image"));
        Assert.Equal("rgba32", image.Format);
        Assert.Equal(rgba, image.Pixels);
    }

    private static Graph DecomposeGraph(ImageMap8? image, out Node decompose)
    {
        var registry = StandardNodes.Create();
        var graph = new Graph();
        decompose = graph.AddNode(registry["image.decompose"].Create());
        graph.Connect(graph.AddNode(ImageSource("test.img-src", image)).Output<ImageMap8>("image"), decompose.Input<ImageMap8>("image"));
        return graph;
    }

    [Fact]
    public async Task Decompose_SplitsRgb24IntoByteChannels()
    {
        var graph = DecomposeGraph(new ImageMap8(2, 1, new byte[] { 10, 20, 30, 40, 50, 60 }, "rgb24"), out var decompose);
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(decompose);
        var r = Assert.IsType<byte[,]>(evaluator.TryGetOutput(decompose, "r"));
        var g = Assert.IsType<byte[,]>(evaluator.TryGetOutput(decompose, "g"));
        var b = Assert.IsType<byte[,]>(evaluator.TryGetOutput(decompose, "b"));
        Assert.Equal((10, 40), (r[0, 0], r[0, 1]));
        Assert.Equal((20, 50), (g[0, 0], g[0, 1]));
        Assert.Equal((30, 60), (b[0, 0], b[0, 1]));
    }

    [Fact]
    public async Task Decompose_GreyImage_IsNulled()
    {
        var graph = DecomposeGraph(new ImageMap8(1, 1, new byte[] { 123 }, "gray8"), out var decompose);
        var ex = await Record.ExceptionAsync(async () => await new GraphEvaluator(graph).PullNodeAsync(decompose));
        Assert.Equal(NodeStatus.Nulled, decompose.Status);
        Assert.Contains("rgb24", Assert.IsType<NodeConfigurationException>(ex).Message);
    }

    [Fact]
    public async Task Decompose_NullImage_IsNulled()
    {
        var graph = DecomposeGraph(null, out var decompose);
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(decompose);
        Assert.Null(evaluator.TryGetOutput(decompose, "r"));
        Assert.Null(evaluator.TryGetOutput(decompose, "b"));
        Assert.Equal(NodeStatus.Nulled, decompose.Status);
    }

    [Fact]
    public async Task Decompose_ThenRgbRasterize_RoundTrips()
    {
        // The data spans 0..255, so the rasterizer's auto range is the full byte range and the
        // decomposed bytes pass through untouched (a byte-exact round trip).
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var decompose = graph.AddNode(registry["image.decompose"].Create());
        var rgb = graph.AddNode(registry["rasterize.rgb24.uint8"].Create());
        var original = new ImageMap8(2, 2, new byte[] { 0, 128, 255, 10, 20, 30, 40, 50, 60, 70, 80, 90 }, "rgb24");
        graph.Connect(graph.AddNode(ImageSource("test.img-src", original)).Output<ImageMap8>("image"), decompose.Input<ImageMap8>("image"));
        graph.Connect(decompose.Output<byte[,]>("r"), rgb.Input<byte[,]>("r"));
        graph.Connect(decompose.Output<byte[,]>("g"), rgb.Input<byte[,]>("g"));
        graph.Connect(decompose.Output<byte[,]>("b"), rgb.Input<byte[,]>("b"));
        var image = await new GraphEvaluator(graph).PullAsync<ImageMap8>(rgb.Output<ImageMap8>("image"));
        Assert.Equal("rgb24", image.Format);
        Assert.Equal(original.Pixels, image.Pixels);
    }

    // ── Typed rasterizer min/max: defaults are the type's own bounds; the default pair means "auto" ──

    [Fact]
    public void TypedRasterizers_DefaultMinMax_ToTypeBounds()
    {
        var registry = StandardNodes.Create();
        var cases = new (string Id, object Min, object Max)[]
        {
            ("rasterize.int8", sbyte.MinValue, sbyte.MaxValue),
            ("rasterize.int16", short.MinValue, short.MaxValue),
            ("rasterize.int32", int.MinValue, int.MaxValue),
            ("rasterize.uint8", (byte)0, byte.MaxValue),
            ("rasterize.uint32", 0u, uint.MaxValue),
            ("rasterize.uint4", new UInt4(0), new UInt4(15)),
            ("rasterize.float32", float.MinValue, float.MaxValue),
            ("rasterize.float64", double.MinValue, double.MaxValue),
        };
        foreach (var (id, min, max) in cases)
        {
            var inputs = registry[id].Inputs;
            Assert.True(object.Equals(min, inputs.Single(p => p.Name == "min").DefaultValue), $"min default for {id}");
            Assert.True(object.Equals(max, inputs.Single(p => p.Name == "max").DefaultValue), $"max default for {id}");
        }
    }

    [Fact]
    public async Task Uint4_DefaultsStillMeanAuto_ScalesToData()
    {
        // min/max left at their defaults (the type's own 0/15) = auto: a 2..6 map must still
        // span the full 0..255 output range (not be pinned to the type's full range).
        var image = await RenderAsync("rasterize.uint4", new UInt4[,] { { new UInt4(2), new UInt4(4), new UInt4(6) } });
        Assert.Equal(0, image.Pixels[0]);
        Assert.InRange(image.Pixels[1], 127, 128);
        Assert.Equal(255, image.Pixels[2]);
    }

    [Fact]
    public async Task Uint4_MinMaxTypedAsText_AreRespected()
    {
        // The workflow that used to fail: min/max typed as TEXT into UInt4 slots (as the GUI
        // commits them). The explicit 2..6 range must be honored, not dropped back to auto.
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var data = new UInt4[,] { { new UInt4(0), new UInt4(3), new UInt4(12) } };
        var rasterize = graph.AddNode(registry["rasterize.uint4"].Create());
        graph.Connect(graph.AddNode(Source2D<UInt4>("test.uint4-src", data)).Output<UInt4[,]>("value"),
            rasterize.Input<UInt4[,]>("value"));
        rasterize.SetValue("min", "2");
        rasterize.SetValue("max", "6");

        var image = await new GraphEvaluator(graph).PullAsync<ImageMap8>(rasterize.Output<ImageMap8>("image"));
        Assert.Equal(0, image.Pixels[0]);            // 0  clamped to min
        Assert.InRange(image.Pixels[1], 60, 67);    // 3  = (3-2)/(6-2) = 1/4 of the range
        Assert.Equal(255, image.Pixels[2]);         // 12 clamped to max
    }

    [Fact]
    public async Task Int16_ExplicitNegativeRange_IsRespected()
    {
        // The old "negative bound = auto" rule made explicit negative ranges impossible to express.
        // Data -200..0 with an explicit -100..0 window: the -200 and -100 samples must both land
        // at (or clamp to) black, which auto-scaling would not do for -100.
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var data = new short[,] { { -200, -100, 0 } };
        var rasterize = graph.AddNode(registry["rasterize.int16"].Create());
        graph.Connect(graph.AddNode(Source2D<short>("test.i16-src", data)).Output<short[,]>("value"),
            rasterize.Input<short[,]>("value"));
        rasterize.SetValue("min", -100);
        rasterize.SetValue("max", 0);

        var image = await new GraphEvaluator(graph).PullAsync<ImageMap8>(rasterize.Output<ImageMap8>("image"));
        Assert.Equal(0, image.Pixels[0]);   // -200 clamped to min
        Assert.Equal(0, image.Pixels[1]);  // -100 = min exactly (auto would put it at ~127)
        Assert.Equal(255, image.Pixels[2]);
    }

    [Fact]
    public async Task DegenerateMinMax_StillMeansAuto()
    {
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var data = new byte[,] { { 10, 20, 30 } };
        var rasterize = graph.AddNode(registry["rasterize.uint8"].Create());
        graph.Connect(graph.AddNode(Source2D<byte>("test.u8-src", data)).Output<byte[,]>("value"),
            rasterize.Input<byte[,]>("value"));
        rasterize.SetValue("min", 0);
        rasterize.SetValue("max", 0); // max <= min = auto

        var image = await new GraphEvaluator(graph).PullAsync<ImageMap8>(rasterize.Output<ImageMap8>("image"));
        Assert.Equal(0, image.Pixels[0]);
        Assert.InRange(image.Pixels[1], 127, 128);
        Assert.Equal(255, image.Pixels[2]);
    }

    // ── colorMode regression: a changed colorMode must be reflected when the graph is re-run ──

    [Fact]
    public async Task Uint4_ColorModeChange_IsReflectedOnRerun()
    {
        // Greyscale then Hue on the SAME node/evaluator: the re-run must produce the (different)
        // hue image, not replay the cached grey one.
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var data = new UInt4[,] { { new UInt4(0), new UInt4(7), new UInt4(15) } };
        var rasterize = graph.AddNode(registry["rasterize.uint4"].Create());
        graph.Connect(graph.AddNode(Source2D<UInt4>("test.cmode-src", data)).Output<UInt4[,]>("value"),
            rasterize.Input<UInt4[,]>("value"));

        var evaluator = new GraphEvaluator(graph);
        var grey = await evaluator.PullAsync<ImageMap8>(rasterize.Output<ImageMap8>("image"));
        Assert.Equal("gray8", grey.Format);

        rasterize.SetValue("colorMode", PreviewColorMode.Hue);
        var hue = await evaluator.PullAsync<ImageMap8>(rasterize.Output<ImageMap8>("image"));
        Assert.Equal("rgb24", hue.Format);
        Assert.NotEqual(grey.Pixels, hue.Pixels);
    }
}