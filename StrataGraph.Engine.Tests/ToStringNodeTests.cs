using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

public class ToStringNodeTests
{
    /// <summary>Runs a <c>string.convert</c> node on the given value and returns its "text" output.</summary>
    private static async Task<object?> Pull(object? value)
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(new TestFunctionNodeType("test.src",
            null,
            new[] { new PortSpec("value", typeof(object)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value })).Create());
        var node = graph.AddNode(registry["string.convert"].Create());
        graph.Connect(source.Output<object>("value"), node.Input<object>("value"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        return evaluator.TryGetOutput(node, "text");
    }

    [Fact]
    public async Task Scalars_FormatAsStrings()
    {
        Assert.Equal("42", (string?)await Pull(42));
        Assert.Equal("True", (string?)await Pull(true));
        Assert.Equal("hi", (string?)await Pull("hi"));
    }

    [Fact]
    public async Task Enums_FormatByMemberName()
    {
        Assert.Equal("Hue", (string?)await Pull(PreviewColorMode.Hue));
    }

    [Fact]
    public async Task Arrays_ShowTypeAndShape()
    {
        Assert.Equal("Float32[2,3]", (string?)await Pull(new float[2, 3]));
        Assert.Equal("UInt8[4]", (string?)await Pull(new byte[4]));
    }

    [Fact]
    public async Task Image_ShowsSizeAndFormat()
    {
        var img = new ImageMap8(4, 2, new byte[24], "rgb24");
        Assert.Equal("Image 4×2 · rgb24", (string?)await Pull(img));
    }

    [Fact]
    public async Task Null_PassesThroughNull()
    {
        Assert.Null(await Pull(null));
    }

    [Fact]
    public void Registry_ContainsBothStringNodes()
    {
        var registry = StandardNodes.Create();
        Assert.Contains(registry.All, t => t.Id == "string.convert");
        Assert.Contains(registry.All, t => t.Id == "string.preview");
        Assert.IsAssignableFrom<IStringPreviewNodeType>(registry["string.preview"]);
        Assert.Equal("Text", registry["string.convert"].Group);
    }

    [Fact]
    public async Task ToString_CanConnectTo_StringPreview()
    {
        // Both the "To String" output and the "String Preview" input are declared string, so they must
        // connect (no TypeMismatch) and the preview must pass the converted text through.
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var src = graph.AddNode(new TestFunctionNodeType("test.src",
            null,
            new[] { new PortSpec("value", typeof(object)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = 42 })).Create());
        var toStr = graph.AddNode(registry["string.convert"].Create());
        var preview = graph.AddNode(registry["string.preview"].Create());

        graph.Connect(src.Output<object>("value"), toStr.Input<object>("value"));
        var conn = graph.Connect(toStr.Output<string>("text"), preview.Input<string>("text"));
        Assert.Same(toStr, conn.SourceNode);
        Assert.Same(preview, conn.TargetNode);

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(preview);
        Assert.Equal("42", (string?)evaluator.TryGetOutput(preview, "text"));
    }
}