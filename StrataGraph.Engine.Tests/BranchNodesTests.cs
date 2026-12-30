using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The branching node family: the <c>flow.*</c> nodes that act on the booleans the <c>compare.*</c> and
/// <c>logic.*</c> nodes produce. <c>flow.branch</c> routes a value by a test, <c>flow.switch</c> selects
/// element-wise by a mask, and <c>flow.inrange</c>/<c>flow.notinrange</c> turn a numeric band into a mask.
/// Null is data throughout: an absent branch stays null instead of faulting the run.
/// </summary>
public class BranchNodesTests
{
    /// <summary>A source node whose single "value" output carries <paramref name="value"/>, typed by the port it feeds.</summary>
    private static Node Source(Graph graph, string id, object? value, Type portType)
        => graph.AddNode(new TestFunctionNodeType(id, null,
            new[] { new PortSpec("value", portType) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value })).Create());

    /// <summary>
    /// The port type a source must declare to feed the named input of <paramref name="nodeId"/>: the port's own
    /// declared type, so the graph's connection check sees what the node actually expects (an <c>AnyRank&lt;T&gt;</c>
    /// slot is not an <c>Object</c> slot — the two are checked against each other by type identity).
    /// </summary>
    private static Type PortTypeOf(string nodeId, string name)
        => StandardNodes.Create()[nodeId].Inputs.First(p => p.Name == name).DataType;

    /// <summary>Feeds the named inputs by port name (skipping nulls, which leave the slot unwired) and pulls one output.</summary>
    private static async Task<object?> Pull(string nodeId, IReadOnlyDictionary<string, object?> inputs, string output)
    {
        var (evaluator, node) = Run(nodeId, inputs);
        await evaluator.PullNodeAsync(node);
        return evaluator.TryGetOutput(node, output);
    }

    /// <summary>Feeds the named inputs and reads back every output the node produced.</summary>
    private static async Task<Dictionary<string, object?>> PullAll(string nodeId, IReadOnlyDictionary<string, object?> inputs)
    {
        var (evaluator, node) = Run(nodeId, inputs);
        await evaluator.PullNodeAsync(node);
        return node.Outputs.Select(p => p.Name).ToDictionary(name => name, name => evaluator.TryGetOutput(node, name)!);
    }

    /// <summary>
    /// Builds a graph holding one node of <paramref name="nodeId"/>, wired to the given inputs. Each source is
    /// typed by the port it feeds, because the graph checks a connection's declared types (an <c>Int32</c>
    /// output does not satisfy a <c>Bool[*]</c> input even when the value would convert).
    /// </summary>
    private static (GraphEvaluator evaluator, Node node) Run(string nodeId, IReadOnlyDictionary<string, object?> inputs)
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry[nodeId].Create());
        foreach (var (name, value) in inputs)
        {
            if (value is null) continue;   // an unwired slot keeps its declared default
            var target = (InputPort)node.Inputs.First(p => p.Name == name);
            graph.Connect((OutputPort)Source(graph, $"test.{name}", value, target.DataType).Outputs.First(p => p.Name == "value"), target);
        }
        return (new GraphEvaluator(graph), node);
    }

    private static IReadOnlyDictionary<string, object?> Of(params (string Name, object? Value)[] values)
        => values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal);

    /// <summary>
    /// The phrase every null-as-data path in this family reports. A null mark is not a failure — the run still
    /// completes and the node shows blue — so tests assert on the message rather than on a red status.
    /// </summary>
    private const string NullCondition = "null or unconnected";

    // -- flow.branch --------------------------------------------------------------------------------

    [Fact]
    public async Task SelectScore_PreservesPayloadAndBreaksTiesBySlot()
    {
        var payload = new int[,] { { 1, 2 } };
        var result = await PullAll("flow.selectscore", Of(("score1", -3d), ("score2", -1d), ("score3", -1d), ("value2", payload)));
        Assert.Same(payload, result["value"]);
        Assert.Equal(2, result["index"]);
        Assert.Equal(-1d, result["score"]);
        Assert.Equal(3, await Pull("flow.selectscore", Of(("score2", 1d), ("score3", 0d), ("lowest", true)), "index"));
        Assert.Null(await Pull("flow.selectscore", Of(("score1", double.NaN), ("score3", double.PositiveInfinity)), "score"));
    }

    [Fact]
    public async Task Branch_ScalarSelectsOneOfTwoValues()
    {
        Assert.Equal(10, await Pull("flow.branch", Of(("condition", true), ("true", 10), ("false", 20)), "value"));
        Assert.Equal(20, await Pull("flow.branch", Of(("condition", false), ("true", 10), ("false", 20)), "value"));
    }

    [Fact]
    public async Task Branch_ComparesAgainstAComparisonNode()
    {
        // The intended chain: a compare node decides, the branch acts on the decision.
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = Source(graph, "test.value", 5, typeof(int));
        var less = graph.AddNode(registry["compare.less"].Create());
        // A comparison compares two operands: with "b" left unwired the node has nothing to compare against
        // and takes its null-as-data path, so the test must give it both sides.
        less.SetValue("b", 10);
        graph.Connect(source.Output<int>("value"), less.Input<object>("a"));

        var branch = graph.AddNode(registry["flow.branch"].Create());
        // "condition" is an AnyRank<Bool> slot (it accepts a Bool, a Bool[], or a field), not a plain
        // Object slot, so it is looked up by that type. The branch's "true"/"false" slots are Any.
        graph.Connect(less.Output<AnyRank<bool>>("value"), branch.Input<AnyRank<bool>>("condition"));
        graph.Connect(Source(graph, "test.yes", "in range", typeof(object)).Output<object>("value"),
            branch.Input<object>("true"));
        graph.Connect(Source(graph, "test.no", "out of range", typeof(object)).Output<object>("value"),
            branch.Input<object>("false"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(branch);
        Assert.Equal("in range", evaluator.TryGetOutput(branch, "value"));
    }

    [Fact]
    public async Task Branch_UnwiredCondition_TakesNoBranch()
    {
        // A null test is not "false": nothing has decided yet, so no value is selected and the node
        // reports it (blue — the run still completes) rather than silently taking one branch.
        var (evaluator, node) = Run("flow.branch", Of(("true", 10), ("false", 20)));
        await evaluator.PullNodeAsync(node);
        Assert.Equal(NodeStatus.Nulled, node.Status);
        Assert.Null(evaluator.TryGetOutput(node, "value"));
        Assert.Null(evaluator.TryGetOutput(node, "condition"));
        Assert.True(node.StatusMessage?.Contains(NullCondition) ?? false, node.StatusMessage);
    }

    [Fact]
    public async Task Branch_ArrayCondition_UsesItsFirstElement()
    {
        Assert.Equal("yes", await Pull("flow.branch",
            Of(("condition", new[] { true, false }), ("true", "yes"), ("false", "no")), "value"));
        Assert.Equal("no", await Pull("flow.branch",
            Of(("condition", new[] { false, true }), ("true", "yes"), ("false", "no")), "value"));
    }
    // -- flow.switch --------------------------------------------------------------------------------

    [Fact]
    public async Task Switch_ScalarMask_SelectsOneWholeOperand()
    {
        Assert.Equal(10, await Pull("flow.switch", Of(("condition", true), ("whenTrue", 10), ("whenFalse", 20)), "value"));
        Assert.Equal(20, await Pull("flow.switch", Of(("condition", false), ("whenTrue", 10), ("whenFalse", 20)), "value"));
    }

    [Fact]
    public async Task Switch_MaskArray_SelectsElementWise()
    {
        var result = Assert.IsType<int[]>(await Pull("flow.switch",
            Of(("condition", new[] { true, false, true }), ("whenTrue", new[] { 1, 2, 3 }), ("whenFalse", new[] { 4, 5, 6 })),
            "value"));
        Assert.Equal(new[] { 1, 5, 3 }, result);
    }

    [Fact]
    public async Task Switch_ScalarMask_BroadcastsOverAnOperandArray()
    {
        var result = Assert.IsType<int[]>(await Pull("flow.switch",
            Of(("condition", true), ("whenTrue", new[] { 7, 8, 9 }), ("whenFalse", 0)), "value"));
        Assert.Equal(new[] { 7, 8, 9 }, result);
    }

    [Fact]
    public async Task Switch_IncompatibleShapes_FaultTheNode()
    {
        var (evaluator, node) = Run("flow.switch", Of(
            ("condition", new[] { true, false }),
            ("whenTrue", new[] { 1, 2 }),
            ("whenFalse", new int[,] { { 1, 2, 3 } })));
        await Assert.ThrowsAnyAsync<Exception>(async () => await evaluator.PullNodeAsync(node));
        Assert.Equal(NodeStatus.Failed, node.Status);
    }

    [Fact]
    public async Task Switch_UnwiredMask_PassesACandidateThrough()
    {
        var outputs = await PullAll("flow.switch", Of(("whenTrue", 10), ("whenFalse", 20)));
        Assert.Equal(10, outputs["value"]);
        Assert.Null(outputs["condition"]);
    }

    // -- flow.inrange / flow.notinrange ------------------------------------------------------------

    [Fact]
    public async Task InRange_Scalar_TestsTheInclusiveBand()
    {
        var (evaluator, node) = Run("flow.inrange", Of(("value", 5), ("minimum", 0), ("maximum", 10)));
        await evaluator.PullNodeAsync(node);
        Assert.Equal(true, evaluator.TryGetOutput(node, "inRange"));
    }

    [Fact]
    public async Task InRange_Array_IsElementWise()
    {
        var result = Assert.IsType<bool[]>(await Pull("flow.inrange",
            Of(("value", new[] { -1, 0, 5, 10, 11 }), ("minimum", 0), ("maximum", 10)), "inRange"));
        Assert.Equal(new[] { false, true, true, true, false }, result);
    }

    [Fact]
    public async Task NotInRange_IsTheComplementOfInRange()
    {
        var values = new[] { -1, 0, 5, 10, 11 };
        var inside = Assert.IsType<bool[]>(await Pull("flow.inrange",
            Of(("value", values), ("minimum", 0), ("maximum", 10)), "inRange"));
        var outside = Assert.IsType<bool[]>(await Pull("flow.notinrange",
            Of(("value", values), ("minimum", 0), ("maximum", 10)), "inRange"));
        Assert.Equal(new[] { false, true, true, true, false }, inside);
        Assert.Equal(new[] { true, false, false, false, true }, outside);
    }

    [Fact]
    public async Task InRange_EmptyBand_FaultsTheNode()
    {
        // A band with minimum above maximum selects nothing: that is a mistake in the graph, not empty data,
        // so the node raises rather than quietly reporting "nothing is in range". The evaluator treats a
        // NodeConfigurationException as a soft outcome — the run still completes, the node shows blue —
        // but the reason must reach the user, so assert on the message, not on a red status.
        var (evaluator, node) = Run("flow.inrange", Of(("value", 5), ("minimum", 10), ("maximum", 0)));
        var error = await Assert.ThrowsAnyAsync<Exception>(async () => await evaluator.PullNodeAsync(node));
        Assert.Contains("band is empty", GetMessageChain(error));
        Assert.True(node.Status is NodeStatus.Nulled or NodeStatus.Failed, node.Status.ToString());
        Assert.Contains("band is empty", node.StatusMessage ?? string.Empty);
    }

    /// <summary>Every message in an exception's inner chain, so a test can assert on the reason, not just the type.</summary>
    private static string GetMessageChain(Exception error)
    {
        var text = new System.Text.StringBuilder();
        for (var current = error; current is not null; current = current.InnerException)
            text.Append(current.Message).Append(' ');
        return text.ToString();
    }

    // -- compare.between ----------------------------------------------------------------------------

    [Fact]
    public async Task Between_Scalar_AndArray()
    {
        Assert.Equal(true, await Pull("compare.between", Of(("value", 5), ("minimum", 0), ("maximum", 10)), "value"));
        Assert.Equal(false, await Pull("compare.between", Of(("value", 50), ("minimum", 0), ("maximum", 10)), "value"));

        var result = Assert.IsType<bool[]>(await Pull("compare.between",
            Of(("value", new[] { -1, 0, 5, 10, 11 }), ("minimum", 0), ("maximum", 10)), "value"));
        Assert.Equal(new[] { false, true, true, true, false }, result);
    }

    [Fact]
    public async Task Between_BoundsCanBeWired()
    {
        // The bounds are ordinary settable slots, so they take a wire like any other operand.
        var (evaluator, node) = Run("compare.between", Of(
            ("value", new[] { 1, 5, 9 }),
            ("minimum", 2),
            ("maximum", 8)));
        await evaluator.PullNodeAsync(node);
        Assert.Equal(new[] { false, true, false }, Assert.IsType<bool[]>(evaluator.TryGetOutput(node, "value")));
    }

    // -- registry / palette -------------------------------------------------------------------------

    [Fact]
    public void BranchNodes_AreRegisteredInTheFlowGroup()
    {
        var registry = StandardNodes.Create();
        foreach (var id in new[] { "flow.branch", "flow.switch", "flow.inrange", "flow.notinrange" })
        {
            Assert.True(registry.Contains(id), $"'{id}' should be registered.");
            Assert.Equal("Flow", registry[id].Group);
        }
        Assert.Equal("Compare", registry["compare.between"].Group);
    }

    [Fact]
    public void BranchNodes_Clone_PreservesTheirConfiguration()
    {
        var node = StandardNodes.Create()["flow.inrange"].Create();
        node.SetValue("minimum", 3);
        node.SetValue("maximum", 7);

        var clone = node.Clone();
        Assert.Equal(3d, clone.GetValue("minimum"));
        Assert.Equal(7d, clone.GetValue("maximum"));
        Assert.Equal(node.Type.Id, clone.Type.Id);
    }
}