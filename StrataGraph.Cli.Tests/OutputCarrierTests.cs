using System.Text.Json.Nodes;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Cli.Tests;

/// <summary>
/// The JSON output carrier: simple values are emitted inline, complex payloads (an <see cref="ISavable"/>,
/// a <see cref="StreamValue"/>, an <see cref="ImageMap8"/>) become self-describing reference descriptors, and
/// the <c>--out:</c>/<c>--o:</c> requested set filters which outputs are surfaced.
/// </summary>
public class OutputCarrierTests
{
    private sealed class FakeSavable : ISavable
    {
        public byte[] ToBytes() => new byte[] { 1, 2, 3, 4 };
        public string? SuggestedExtension => "bin";
    }

    [Fact]
    public void Build_SimpleValues_AreInline()
    {
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["text"] = "hello",
            ["count"] = 42,
            ["flag"] = true,
            ["nothing"] = null,
        };
        var carrier = OutputCarrier.Build(outputs, requested: null);

        Assert.Equal("hello", carrier["text"]?.GetValue<string>());
        Assert.Equal(42, carrier["count"]?.GetValue<int>());
        Assert.True(carrier["flag"]?.GetValue<bool>());
        Assert.Null(carrier["nothing"]);
    }

    [Fact]
    public void Build_Savable_BecomesAReferenceDescriptor()
    {
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["file"] = new FakeSavable(),
        };
        var carrier = OutputCarrier.Build(outputs, requested: null);
        var node = (JsonObject)carrier["file"]!;

        Assert.Equal("savable", node["$type"]?.GetValue<string>());
        Assert.Equal(4L, node["$bytes"]?.GetValue<long>());
        Assert.Equal("bin", node["$ext"]?.GetValue<string>());
    }

    [Fact]
    public void Build_Stream_BecomesAReferenceDescriptor()
    {
        var stream = new StreamValue(new MemoryStream(new byte[] { 1, 2, 3 }));
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal) { ["pipe"] = stream };
        var carrier = OutputCarrier.Build(outputs, requested: null);
        var node = (JsonObject)carrier["pipe"]!;

        Assert.Equal("stream", node["$type"]?.GetValue<string>());
        Assert.True(node["$canRead"]?.GetValue<bool>());
        Assert.Equal(3, node["$length"]?.GetValue<long>());
    }

    [Fact]
    public void Build_RequestedSet_FiltersOutputs()
    {
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["keep"] = 1,
            ["drop"] = 2,
        };
        var carrier = OutputCarrier.Build(outputs, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "keep" });

        Assert.True(carrier.ContainsKey("keep"));
        Assert.False(carrier.ContainsKey("drop"));
    }

    [Fact]
    public void Build_EmptyRequestedSet_IncludesEverything()
    {
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["a"] = 1,
            ["b"] = 2,
        };
        var carrier = OutputCarrier.Build(outputs, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(2, carrier.Count);
    }

    [Fact]
    public void RenderValue_SmallArrayOfScalars_IsInlineArray()
    {
        var node = OutputCarrier.RenderValue(new[] { 1, 2, 3 });
        var array = Assert.IsType<JsonArray>(node);
        Assert.Equal(3, array.Count);
    }

    [Fact]
    public void RenderValue_UnknownComplexPayload_IsAReferenceDescriptor()
    {
        // A multidimensional array (a plug-field-like payload) becomes a reference descriptor, not an inline array.
        var node = OutputCarrier.RenderValue(new int[2, 2]);
        var obj = Assert.IsType<JsonObject>(node);
        Assert.Equal("payload", obj["$type"]?.GetValue<string>());
        Assert.NotNull(obj["$runtimeType"]);
    }
}