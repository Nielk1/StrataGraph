using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The math / logic / comparison node family: element-wise, rank-agnostic (<c>[*]</c>), C#-style casting —
/// the math nodes' result is the node's declared element type and the operands are coerced to it (a non-numeric
/// operand faults the node at runtime); the logic and comparison nodes are rank-agnostic booleans.
/// </summary>
public class MathLogicCompareTests
{
    /// <summary>A source node whose single "value" output carries <paramref name="value"/> (typed by its runtime type).</summary>
    private static Node Source(string id, object value)
        => new TestFunctionNodeType(id, null,
            new[] { new PortSpec("value", value.GetType()) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value })).Create();

    /// <summary>Feeds <paramref name="a"/>, <paramref name="b"/> to a binary node's "a"/"b" inputs and pulls its "value" output.</summary>
    private static async Task<object?> PullBinary(string nodeId, object a, object b)
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry[nodeId].Create());
        var sa = graph.AddNode(Source("test.a", a));
        var sb = graph.AddNode(Source("test.b", b));
        graph.Connect((OutputPort)sa.Outputs.First(p => p.Name == "value"), (InputPort)node.Inputs.First(p => p.Name == "a"));
        graph.Connect((OutputPort)sb.Outputs.First(p => p.Name == "value"), (InputPort)node.Inputs.First(p => p.Name == "b"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        return evaluator.TryGetOutput(node, "value");
    }

    /// <summary>Feeds <paramref name="value"/> to a unary node's "value" input and pulls its "value" output.</summary>
    private static async Task<object?> PullUnary(string nodeId, object value)
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry[nodeId].Create());
        var sv = graph.AddNode(Source("test.value", value));
        graph.Connect((OutputPort)sv.Outputs.First(p => p.Name == "value"), (InputPort)node.Inputs.First(p => p.Name == "value"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        return evaluator.TryGetOutput(node, "value");
    }

    [Fact]
    public async Task Add_Scalar()
        => Assert.Equal(5, await PullBinary("math.add.int32", 2, 3));

    [Fact]
    public async Task Add_Array_ElementWise()
        => Assert.Equal(new int[] { 5, 7, 9 }, await PullBinary("math.add.int32", new int[] { 1, 2, 3 }, new int[] { 4, 5, 6 }));

    [Fact]
    public async Task Add_ScalarBroadcastsToTheOther()
    {
        Assert.Equal(new int[] { 3, 4, 5 }, await PullBinary("math.add.int32", 2, new int[] { 1, 2, 3 }));
        Assert.Equal(new int[] { 3, 4, 5 }, await PullBinary("math.add.int32", new int[] { 1, 2, 3 }, 2));
    }

    [Fact]
    public async Task Add_CoercesOperandsToTheDeclaredType()
    {
        // int + int, declared as float -> a float result (the declared output type wins, C#-style).
        Assert.Equal(5.0f, Assert.IsType<float>(await PullBinary("math.add.float32", 2, 3)));
        // float + int, declared as int -> the float operand is converted to int (rounded) first: 1.9f -> 2, so 2 + 2 = 4.
        Assert.Equal(4, Assert.IsType<int>(await PullBinary("math.add.int32", 1.9f, 2)));
    }

    [Fact]
    public async Task Subtract_Multiply_Divide_Modulo()
    {
        Assert.Equal(1, await PullBinary("math.subtract.int32", 5, 4));
        Assert.Equal(20, await PullBinary("math.multiply.int32", 5, 4));
        Assert.Equal(2, await PullBinary("math.divide.int32", 10, 4));
        Assert.Equal(2, await PullBinary("math.modulo.int32", 10, 4));
    }

    [Fact]
    public async Task Negate_And_Absolute()
    {
        Assert.Equal(-5, await PullUnary("math.negate.int32", 5));
        Assert.Equal(5, await PullUnary("math.absolute.int32", -5));
        Assert.Equal(5, await PullUnary("math.absolute.int32", 5));
    }

    [Fact]
    public async Task Add_2DArray_ElementWise()
    {
        var result = Assert.IsType<int[,]>(await PullBinary("math.add.int32",
            new int[,] { { 1, 2 }, { 3, 4 } }, new int[,] { { 10, 20 }, { 30, 40 } }));
        Assert.Equal(11, result[0, 0]);
        Assert.Equal(22, result[0, 1]);
        Assert.Equal(33, result[1, 0]);
        Assert.Equal(44, result[1, 1]);
    }
    [Fact]
    public async Task And_Or_Xor_Scalar()
    {
        Assert.Equal(true, await PullBinary("logic.and", true, true));
        Assert.Equal(false, await PullBinary("logic.and", true, false));
        Assert.Equal(true, await PullBinary("logic.or", true, false));
        Assert.Equal(false, await PullBinary("logic.or", false, false));
        Assert.Equal(true, await PullBinary("logic.xor", true, false));
        Assert.Equal(false, await PullBinary("logic.xor", true, true));
    }

    [Fact]
    public async Task And_Array_ElementWise()
        => Assert.Equal(new[] { true, false, false },
            await PullBinary("logic.and", new[] { true, true, false }, new[] { true, false, true }));

    [Fact]
    public async Task Compare_Scalar()
    {
        Assert.Equal(true, await PullBinary("compare.equal", 2, 2));
        Assert.Equal(false, await PullBinary("compare.equal", 2, 3));
        Assert.Equal(true, await PullBinary("compare.less", 2, 3));
        Assert.Equal(false, await PullBinary("compare.greater", 2, 3));
        Assert.Equal(true, await PullBinary("compare.lessorequal", 2, 2));
        Assert.Equal(true, await PullBinary("compare.greaterequal", 2, 2));
    }

    [Fact]
    public async Task Compare_Array_ElementWise()
    {
        Assert.Equal(new[] { true, true, false },
            await PullBinary("compare.equal", new int[] { 1, 2, 3 }, new int[] { 1, 2, 4 }));
        Assert.Equal(new[] { true, false, true },
            await PullBinary("compare.less", new int[] { 1, 2, 3 }, new int[] { 2, 2, 4 }));
    }

    [Fact]
    public async Task Math_NonNumericOperand_FaultsTheNode()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry["math.add.float32"].Create());
        var sa = graph.AddNode(Source("test.a", "hello"));
        var sb = graph.AddNode(Source("test.b", 1));
        graph.Connect((OutputPort)sa.Outputs.First(p => p.Name == "value"), (InputPort)node.Inputs.First(p => p.Name == "a"));
        graph.Connect((OutputPort)sb.Outputs.First(p => p.Name == "value"), (InputPort)node.Inputs.First(p => p.Name == "b"));
        var evaluator = new GraphEvaluator(graph);
        await Assert.ThrowsAnyAsync<Exception>(async () => await evaluator.PullNodeAsync(node));
        Assert.Equal(NodeStatus.Failed, node.Status);
    }

    [Fact]
    public async Task Math_DivideByZero_FaultsTheNode()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var node = graph.AddNode(registry["math.divide.int32"].Create());
        var sa = graph.AddNode(Source("test.a", 10));
        var sb = graph.AddNode(Source("test.b", 0));
        graph.Connect((OutputPort)sa.Outputs.First(p => p.Name == "value"), (InputPort)node.Inputs.First(p => p.Name == "a"));
        graph.Connect((OutputPort)sb.Outputs.First(p => p.Name == "value"), (InputPort)node.Inputs.First(p => p.Name == "b"));
        var evaluator = new GraphEvaluator(graph);
        await Assert.ThrowsAnyAsync<Exception>(async () => await evaluator.PullNodeAsync(node));
        Assert.Equal(NodeStatus.Failed, node.Status);
    }

}