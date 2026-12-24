using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>Lazy numeric projection. A host can persist the recipe when Source is a known document snapshot.</summary>
public sealed class QuantizedGrid(object source, int levels, double minimum, double step) : IPlugField2D<double>
{
    public object Source => source;
    public int Levels => levels;
    public double Minimum => minimum;
    public double Step => step;
    private readonly int[] _shape = PlugField.ShapeOf(source);
    public int Rows => _shape[0];
    public int Cols => _shape[1];
    public static double Map(double value,int count,double min,double interval) =>
        min + interval * Math.Clamp(Math.Round((value-min)/interval,MidpointRounding.AwayFromZero),0,count-1);
    public double this[int y,int x] => Map(Convert.ToDouble(PlugField.IndexAt(source,[y,x])), levels, minimum, step);
}

[NodeExport]
public sealed class QuantizeNodeType() : NodeType("field.quantize")
{
    public override string Group => "Fields";
    public override string Name => "Quantize levels";
    public override IReadOnlyList<PortSpec> Inputs { get; } =
    [
        PortSpec.Any("source"), new PortSpec("levels",typeof(int),10,new NumberEditor()),
        new PortSpec("minimum",typeof(float),0f,new NumberEditor()), new PortSpec("step",typeof(float),10f,new NumberEditor())
    ];
    public override IReadOnlyList<PortSpec> Outputs { get; } = [PortSpec.Any("result")];
    public override Node Create() => new QuantizeNode(this);

    private sealed class QuantizeNode(NodeType type) : Node(type)
    {
        public override ValueTask<IReadOnlyDictionary<string,object?>> ComputeAsync(EvaluationContext ctx,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            object source = ctx.GetInput("source")!;
            int levels = ctx.GetInput<int>("levels");
            double minimum = ctx.GetInput<float>("minimum"), step = ctx.GetInput<float>("step");
            if (!PlugField.TryShape(source,out var rank,out var element) || rank != 2 || element == null ||
                !typeof(IConvertible).IsAssignableFrom(element) || element.IsEnum || element == typeof(bool) ||
                levels < 2 || !(step > 0) || !double.IsFinite(minimum + step*(levels-1)))
                throw new NodeConfigurationException(this,"Choose a numeric 2D field, at least two levels and a positive step.");
            return ValueTask.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?>
                { ["result"] = new QuantizedGrid(source,levels,minimum,step) });
        }
    }
}
