using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;
using StrataGraph.Engine.IO;
using StrataGraph.Engine.Types;

namespace StrataGraph.Documents;

public readonly record struct Area(int X, int Y, int Width, int Height)
{
    public bool Contains(int x, int y) => x >= X && x < X + Width && y >= Y && y < Y + Height;
    public static Area Around(int x, int y, int radius, Field field) =>
        new(Math.Max(0,x-radius), Math.Max(0,y-radius),
            Math.Min(field.Width,x+radius+1)-Math.Max(0,x-radius),
            Math.Min(field.Height,y+radius+1)-Math.Max(0,y-radius));
}

public sealed class WorkflowResult
{
    private readonly FieldDocument _doc;
    private readonly long _revision;
    private readonly Field _active;
    private readonly Area? _area;
    public IReadOnlyDictionary<string, Array> Outputs { get; }

    internal WorkflowResult(FieldDocument doc, Field active, long revision, Area? area, Dictionary<string,Array> outputs)
        => (_doc, _active, _revision, _area, Outputs) = (doc, active, revision, area, outputs);

    public Field Apply(bool addCopies = false, Area? selection = null, (int X,int Y,int Radius)? dab = null)
    {
        using var edit = _doc.Begin("Workflow", _revision);
        var written = new HashSet<Field>();
        Field? first = null;
        foreach (var (name, values) in Outputs)
        {
            Field target;
            if (addCopies)
            {
                if (_area != null) throw new InvalidOperationException("A brush cannot add fields.");
                int width = values.GetLength(1), height = values.GetLength(0);
                var domain = _active.Spec.Domain;
                double sx = (double)_active.Width/width, sy = (double)_active.Height/height;
                target = edit.Add("Results", _doc.Unique("Results", name), values, domain with {
                    X = domain.X + (sx-1)*domain.Dx*.5, Z = domain.Z + (sy-1)*domain.Dz*.5,
                    Dx = domain.Dx*sx, Dz = domain.Dz*sy
                }, _active.Spec.Semantic);
            }
            else
            {
                target = name is "Result" or "@active" ? _active : _doc.Find(name);
                if (!written.Add(target)) throw new InvalidOperationException($"Two outputs target {target.Path}.");
                if (_area == null && selection == null) edit.Replace(target, values);
                else
                {
                    var read = _area ?? new Area(0,0,target.Width,target.Height);
                    if (target.Spec.Domain != _active.Spec.Domain || target.Width != _active.Width ||
                        target.Height != _active.Height || values.GetLength(0) != read.Height ||
                        values.GetLength(1) != read.Width || values.GetType().GetElementType() != target.ElementType)
                        throw new InvalidOperationException("Masked outputs must match the active grid and target type.");
                    for (int y = read.Y; y < read.Y+read.Height; y++)
                        for (int x = read.X; x < read.X+read.Width; x++)
                        {
                            if (selection is { } mask && !mask.Contains(x,y)) continue;
                            if (dab is { } b && (x-b.X)*(x-b.X)+(y-b.Y)*(y-b.Y) > b.Radius*b.Radius) continue;
                            edit.Set(target, x, y, values.GetValue(y-read.Y,x-read.X)!);
                        }
                }
            }
            first ??= target;
        }
        edit.Commit();
        return first!;
    }
}

public static class FieldWorkflows
{
    public static Graph Load(string path) => WorkflowSerializer.Load(path, StandardNodes.Create(),
        issue => throw new InvalidDataException(issue));

    public static async Task<WorkflowResult> EvaluateAsync(FieldDocument doc, Field active, Graph template,
        Area? region = null, CancellationToken token = default)
    {
        long revision = doc.Revision;
        var values = await RunAsync(doc,active,template,region,token).ConfigureAwait(false);
        var arrays = new Dictionary<string,Array>();
        foreach (var (key,value) in values)
        {
            token.ThrowIfCancellationRequested();
            arrays.Add(key,Samples.Copy(value));
        }
        return new WorkflowResult(doc,active,revision,region,arrays);
    }

    public static async Task<(string Name,string Extension,byte[] Data)> ExportAsync(FieldDocument doc,
        Field active, Graph template, CancellationToken token = default)
    {
        var values = await RunAsync(doc,active,template,null,token).ConfigureAwait(false);
        if (values.Count != 1) throw new InvalidOperationException("Connect exactly one named output to export a file.");
        var (key,value) = values.Single();
        return value switch
        {
            ISavable file => (key,file.SuggestedExtension ?? "bin",file.ToBytes()),
            ImageMap8 image => (key,"png",ImageEncoders.Encode(image,ImageFormat.Png)),
            _ => throw new InvalidOperationException("Export needs a raster image or a file payload, such as TER Serialize.")
        };
    }

    private static Task<Dictionary<string,object>> RunAsync(FieldDocument doc, Field active, Graph template,
        Area? region = null, CancellationToken token = default)
    {
        doc.Idle();
        if (!doc.Fields.Contains(active)) throw new ArgumentException("Missing active field.");
        var graph = template.Clone();
        var outputs = graph.Nodes.Where(n => n.Type is INamedOutputNodeType && n is not StandardInputStreamNode).ToList();
        if (outputs.Count == 0) throw new InvalidOperationException("Connect at least one named Output node.");
        var needed = new HashSet<Node>();
        void Visit(Node n)
        {
            if (!needed.Add(n)) return;
            if (n is SaveFileNode or StreamSaveNode or SaveImageNode) throw new InvalidOperationException("Remove file writes from the filter path.");
            if (n is DocumentFieldNode input)
            {
                var key = input.GetValue<string>("field");
                var source = key == "@active" ? active : doc.Find(key);
                // A wired CLI fallback must not read files or fail while a document binding exists.
                foreach (var port in n.Inputs.OfType<InputPort>().Where(p => p.IsConnected).ToArray())
                {
                    if (port.Name != "fallback") throw new InvalidOperationException("Use a literal or global field key.");
                    graph.Disconnect(port);
                }
                if (region is not { } r) input.Bind(source.Snapshot());
                else
                {
                    if (source.Width != active.Width || source.Height != active.Height || source.Spec.Domain != active.Spec.Domain ||
                        r.Width <= 0 || r.Height <= 0 || !source.Contains(r.X,r.Y) || !source.Contains(r.X+r.Width-1,r.Y+r.Height-1))
                        throw new InvalidOperationException("Brush inputs must share a grid and contain the requested region.");
                    var sub = Array.CreateInstance(source.ElementType, r.Height, r.Width);
                    for (int y = 0; y < r.Height; y++)
                        Array.Copy(source.Data, (y+r.Y)*source.Width+r.X, sub, y*r.Width, r.Width);
                    input.Bind(sub);
                }
            }
            foreach (var port in n.Inputs.OfType<InputPort>())
                if (port.Upstream != null) Visit(port.Upstream.Owner);
        }
        foreach (var output in outputs) Visit(output);

        // The runner evaluates every node. Keep only requested paths, including no disconnected sinks.
        foreach (var node in graph.Nodes.Where(n => !needed.Contains(n)).ToArray()) graph.RemoveNode(node);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var output in outputs)
        {
            var contract = (INamedOutputNodeType)output.Type;
            string name = output.GetValue<string>(contract.NameParameter);
            if (string.IsNullOrWhiteSpace(name) || !names.Add(name))
                throw new InvalidDataException("Outputs need unique names.");
        }
        return Task.Run(async () =>
        {
            var run = await WorkflowRunner.RunAsync(graph,cancellation: token);
            token.ThrowIfCancellationRequested();
            if (!run.Success) throw new InvalidOperationException(string.Join(Environment.NewLine,run.Errors));
            return names.ToDictionary(name => name, name => run.Outputs.GetValueOrDefault(name)
                ?? throw new InvalidDataException($"Output '{name}' is null."));
        },token);
    }
}
