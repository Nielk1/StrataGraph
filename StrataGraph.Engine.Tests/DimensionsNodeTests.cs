using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The "Dimensions" family: one node per array rank (dimensions1, dimensions2, …), each taking a single Any
/// input and outputting the size of each dimension (as int32), up to its documented rank. A scalar yields 1
/// on every dimension; a missing dimension reports 1; a value with more dimensions than documented
/// contributes only its leading ones.
/// </summary>
public class DimensionsNodeTests
{
    /// <summary>A source node whose single "value" output carries <paramref name="value"/>, typed by its runtime type.</summary>
    private static Node Source(string id, object value)
        => new TestFunctionNodeType(id, null,
            new[] { new PortSpec("value", value.GetType()) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value })).Create();

    /// <summary>Feeds <paramref name="value"/> to a Dimensions node of rank <paramref name="dims"/> and returns all its outputs (dim0, dim1, …).</summary>
    private static async Task<IReadOnlyDictionary<string, object?>> Pull(int dims, object value)
    {
        var graph = new Graph();
        var node = graph.AddNode(new DimensionsNodeType($"test.dimensions{dims}", dims).Create());
        var source = graph.AddNode(Source("test.src", value));
        graph.Connect((OutputPort)source.Outputs.First(p => p.Name == "value"),
                      (InputPort)node.Inputs.First(p => p.Name == "value"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var port in node.Outputs)
            outputs[port.Name] = evaluator.TryGetOutput(node, port.Name);
        return outputs;
    }

    [Fact]
    public void Registry_RegistersADimensionsNodeForEachArrayRankInUse()
    {
        // The built-in nodes use 2-D arrays (T[,]) but no concrete 1-D arrays, so the default registry
        // registers exactly one Dimensions node: dimensions2.
        var registry = StandardNodes.Create();
        Assert.True(registry.Contains("dimensions2"), "missing Dimensions[,] (dimensions2)");
        Assert.False(registry.Contains("dimensions1"), "dimensions1 should not be registered (no 1-D arrays in the built-ins)");
    }

    [Fact]
    public void Names_AreDimensionsWithRankSuffix()
    {
        var d1 = new DimensionsNodeType("dimensions1", 1);
        var d2 = new DimensionsNodeType("dimensions2", 2);
        var d3 = new DimensionsNodeType("dimensions3", 3);
        Assert.Equal("Dimensions[]", d1.Name);
        Assert.Equal("Dimensions[,]", d2.Name);
        Assert.Equal("Dimensions[,,]", d3.Name);
        // The id has no family dot, so the group is set explicitly (not the "Other" fallback).
        Assert.Equal("Dimensions", d2.Group);
    }

    [Fact]
    public void Outputs_AreInt32_OnePerDocumentedDimension()
    {
        var d1 = new DimensionsNodeType("dimensions1", 1);
        var d2 = new DimensionsNodeType("dimensions2", 2);
        Assert.Equal(1, d1.Outputs.Count);
        Assert.Equal(typeof(int), d1.Outputs[0].DataType);
        Assert.Equal(2, d2.Outputs.Count);
        Assert.Equal(typeof(int), d2.Outputs[0].DataType);
        Assert.Equal(typeof(int), d2.Outputs[1].DataType);
    }

    [Fact]
    public async Task Scalar_Input_Yields_One_OnEveryDimension()
    {
        var out1 = await Pull(1, 3.14f);
        Assert.Equal(1, out1["dim0"]);

        var out2 = await Pull(2, 3.14f);
        Assert.Equal(1, out2["dim0"]);
        Assert.Equal(1, out2["dim1"]);
    }

    [Fact]
    public async Task OneDimArray_FirstDimensionIsLength()
    {
        var arr = new float[32];
        var out1 = await Pull(1, arr);
        Assert.Equal(32, out1["dim0"]);

        var out2 = await Pull(2, arr);
        Assert.Equal(32, out2["dim0"]);
        Assert.Equal(1, out2["dim1"]);
    }

    [Fact]
    public async Task TwoDimArray_BothDimensionsAreSizes()
    {
        var arr = new float[32, 1];
        var out2 = await Pull(2, arr);
        Assert.Equal(32, out2["dim0"]);
        Assert.Equal(1, out2["dim1"]);
    }

    [Fact]
    public async Task HigherRankValue_LimitedToDocumentedRank()
    {
        var arr = new float[10, 20];
        var out1 = await Pull(1, arr);
        Assert.Equal(10, out1["dim0"]);

        var out2 = await Pull(2, arr);
        Assert.Equal(10, out2["dim0"]);
        Assert.Equal(20, out2["dim1"]);
    }

    [Fact]
    public void Null_Input_Yields_NullOutputs()
    {
        var graph = new Graph();
        var node = graph.AddNode(new DimensionsNodeType("test.dimensions2", 2).Create());
        var evaluator = new GraphEvaluator(graph);
        evaluator.PullNodeAsync(node).GetAwaiter().GetResult();
        Assert.Null(evaluator.TryGetOutput(node, "dim0"));
        Assert.Null(evaluator.TryGetOutput(node, "dim1"));
    }
}