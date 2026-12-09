using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// Interface input plugs: an input port can be typed as an interface, in which case it accepts any
/// value whose concrete type implements that interface (the value is checked against the interface
/// when it is consumed). A concrete output feeding an interface input whose type it does not
/// implement is rejected at connect time. Outputs are unaffected: an interface-typed output simply
/// carries the concrete value that implements it.
/// </summary>
public class InterfaceInputTests
{
    public interface IShape { }
    public sealed class Circle : IShape { }

    private static Node ShapeSource(string id)
        => new TestFunctionNodeType(id, null,
            new[] { new PortSpec("out", typeof(Circle)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["out"] = new Circle() })).Create();

    private static Node ShapeSink(string id)
        => new TestFunctionNodeType(id,
            new[] { new PortSpec("in", typeof(IShape)) },
            new[] { new PortSpec("result", typeof(IShape)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["result"] = ctx.GetInput<IShape>("in") })).Create();

    [Fact]
    public async Task InterfaceInput_AcceptsAnImplementingConcreteType()
    {
        var graph = new Graph();
        var source = graph.AddNode(ShapeSource("test.ishape-src"));
        var sink = graph.AddNode(ShapeSink("test.ishape-sink"));
        graph.Connect(source.Output<Circle>("out"), sink.Input<IShape>("in")); // Circle implements IShape
        graph.Validate();

        var result = await new GraphEvaluator(graph).PullAsync<IShape>(sink.Output<IShape>("result"));
        Assert.IsType<Circle>(result);
    }

    [Fact]
    public void InterfaceInput_RejectsANonImplementingConcreteType()
    {
        var source = new TestFunctionNodeType("test.ishape-bad", null,
            new[] { new PortSpec("out", typeof(int)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["out"] = 5 })).Create();

        var graph = new Graph();
        var s = graph.AddNode(source);
        var k = graph.AddNode(ShapeSink("test.ishape-sink2"));
        Assert.Throws<TypeMismatchException>(() => graph.Connect(s.Output<int>("out"), k.Input<IShape>("in")));
    }
}