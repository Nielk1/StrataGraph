using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

[NodeExport]
public sealed class FlatHeightNodeType() : NodeType("field.flat")
{
    public override string Name => "Flat height field";
    public override string Group => "Sources";
    public override string Description => "Create a rectangular Float32 field filled with one height.";
    public override IReadOnlyList<PortSpec> Inputs { get; } =
    [
        new PortSpec("width",typeof(int),256,new NumberEditor()),
        new PortSpec("height",typeof(int),256,new NumberEditor()),
        new PortSpec("value",typeof(float),0f,new NumberEditor())
    ];
    public override IReadOnlyList<PortSpec> Outputs { get; } = [new PortSpec("field",typeof(IPlugField2D<float>))];
    public override Node Create() => new FlatHeightNode(this);

    private sealed class FlatHeightNode(NodeType type) : Node(type)
    {
        public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx,CancellationToken cancellation)
        {
            int width=ctx.GetInput<int>("width"), height=ctx.GetInput<int>("height");
            float value=ctx.GetInput<float>("value");
            if (width<2 || height<2 || (long)width*height>16777216 || !float.IsFinite(value))
                throw new NodeConfigurationException(this,"Enter a finite height and a grid of at least 2 × 2 and at most 16 million samples.");
            var data = new float[height,width];
            for (int y=0;y<height;y++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (value!=0) for (int x=0;x<width;x++) data[y,x]=value;
            }
            return ValueTask.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["field"]=PlugField.Wrap(data) });
        }
    }
}
