using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The Linq-ish <c>seq.*</c> collection nodes: a value of any rank (a scalar, a <c>T[]</c>, a <c>T[,]</c>,
/// a plug field) is viewed as a flat sequence of its elements in row-major order; a scalar is a one-element
/// sequence. Reductions (count/first/last/sum/min/max) collapse it to a scalar; transforms (take/skip/
/// reverse/distinct) and generators (range/repeat) produce an array. Null is null-as-data: an absent/null
/// input is an empty sequence, and reductions over an empty sequence yield null rather than aborting.
/// </summary>
public class SequenceNodesTests
{
    private static NodeRegistry Registry = StandardNodes.Create();

    /// <summary>A source node carrying <paramref name="value"/> on its "value" output (Any-typed).</summary>
    private static Node Source(Graph graph, object? value)
        => graph.AddNode(new TestFunctionNodeType("test.src",
            null,
            new[] { PortSpec.Any("value") },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value })).Create());

    /// <summary>
    /// Runs a sequence node on <paramref name="value"/> and returns its first output.
    /// <paramref name="configure"/> may set the node's inline parameters (e.g. "count").
    /// </summary>
    private static async Task<object?> Pull(string typeId, object? value, Action<Node>? configure = null)
    {
        var graph = new Graph();
        var src = Source(graph, value);
        var node = graph.AddNode(Registry[typeId].Create());
        configure?.Invoke(node);
        // Connect the source only when the node actually has a "value" input (generators like seq.range do not).
        var valueInput = node.Inputs.FirstOrDefault(p => p.Name == "value");
        if (valueInput is not null)
            graph.Connect(src.Output<object>("value"), (InputPort<object>)valueInput);
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        return evaluator.TryGetOutput(node, node.Outputs[0].Name);
    }

    [Fact]
    public void Registry_ContainsEverySequenceNode()
    {
        foreach (var id in new[]
        {
            "seq.count", "seq.first", "seq.last", "seq.sum", "seq.min", "seq.max",
            "seq.take", "seq.skip", "seq.reverse", "seq.distinct", "seq.range", "seq.repeat",
        })
            Assert.True(Registry.Contains(id), $"expected '{id}' to be registered");

        // Every sequence node lives in the "Sequence" palette group.
        Assert.All(Registry.All.Where(t => t.Id.StartsWith("seq.", StringComparison.Ordinal)),
            t => Assert.Equal("Sequence", t.Group));
    }

    [Fact]
    public async Task Count_CountsElements_atAnyRank()
    {
        Assert.Equal(1, await Pull("seq.count", "solo"));            // a scalar is one element
        Assert.Equal(0, await Pull("seq.count", null));               // null is an empty sequence
        Assert.Equal(3, await Pull("seq.count", new[] { 1, 2, 3 }));
        Assert.Equal(4, await Pull("seq.count", new[,] { { 1, 2 }, { 3, 4 } }));
    }

    [Fact]
    public async Task FirstLast_PickEndElements_nullWhenEmpty()
    {
        Assert.Equal(1, await Pull("seq.first", new[] { 1, 2, 3 }));
        Assert.Equal(3, await Pull("seq.last", new[] { 1, 2, 3 }));
        Assert.Equal("solo", await Pull("seq.first", "solo"));       // a scalar is a one-element sequence
        Assert.Null(await Pull("seq.first", null));                   // empty sequence -> null
        Assert.Null(await Pull("seq.last", null));
    }

    [Fact]
    public async Task Sum_MinMax_ReduceNumbers()
    {
        Assert.Equal(6d, await Pull("seq.sum", new[] { 1, 2, 3 }));
        Assert.Equal(1, await Pull("seq.min", new[] { 3, 1, 2 }));
        Assert.Equal(3, await Pull("seq.max", new[] { 3, 1, 2 }));
        Assert.Null(await Pull("seq.min", null));
        Assert.Null(await Pull("seq.max", null));
    }

    [Fact]
    public async Task Sum_EmptySequence_IsNull()
    {
        // An empty sequence sums to null (null-as-data), not 0.
        Assert.Null(await Pull("seq.sum", null));
        Assert.Null(await Pull("seq.sum", new int[0]));
    }

    [Fact]
    public async Task TakeSkip_SliceSequences()
    {
        Assert.Equal(new[] { 1, 2 }, (int[]?)await Pull("seq.take", new[] { 1, 2, 3 }, n => n.SetValue("count", 2)));
        Assert.Equal(new[] { 3 }, (int[]?)await Pull("seq.skip", new[] { 1, 2, 3 }, n => n.SetValue("count", 2)));
        // Count is clamped to the sequence length.
        Assert.Equal(new[] { 1, 2, 3 }, (int[]?)await Pull("seq.take", new[] { 1, 2, 3 }, n => n.SetValue("count", 99)));
        Assert.Empty((int[]?)await Pull("seq.skip", new[] { 1, 2, 3 }, n => n.SetValue("count", 99)));
    }

    [Fact]
    public async Task Reverse_ReordersElements()
    {
        Assert.Equal(new[] { 3, 2, 1 }, (int[]?)await Pull("seq.reverse", new[] { 1, 2, 3 }));
        Assert.Equal(new[] { "solo" }, (string[]?)await Pull("seq.reverse", "solo")); // a scalar is one element
    }

    [Fact]
    public async Task Distinct_RemovesDuplicates_inFirstOccurrenceOrder()
    {
        Assert.Equal(new[] { 1, 2, 3 }, (int[]?)await Pull("seq.distinct", new[] { 1, 2, 1, 3, 2 }));
        Assert.Equal(new[] { "a", "b" }, (string[]?)await Pull("seq.distinct", new[] { "a", "b", "a" }));
    }

    [Fact]
    public async Task Range_GeneratesAnArithmeticSequence()
    {
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, (int[]?)await Pull("seq.range", null,
            n => { n.SetValue("start", 0); n.SetValue("count", 5); }));
        Assert.Equal(new[] { 5, 6, 7 }, (int[]?)await Pull("seq.range", null,
            n => { n.SetValue("start", 5); n.SetValue("count", 3); }));
        Assert.Empty((int[]?)await Pull("seq.range", null, n => n.SetValue("count", 0)));
    }

    [Fact]
    public async Task Repeat_DuplicatesAValue()
    {
        Assert.Equal(new[] { "x", "x", "x" }, (string[]?)await Pull("seq.repeat", "x", n => n.SetValue("count", 3)));
        Assert.Empty((int[]?)await Pull("seq.repeat", 7, n => n.SetValue("count", 0)));
    }
}