namespace StrataGraph.Documents;

/// <summary>Position in meters. U and V map the mesh back to the source grid for editing.</summary>
public readonly record struct SurfaceVertex(double X,double Y,double Z,double U,double V);
public sealed record SurfaceMesh(SurfaceVertex[] Vertices,int[] Indices);
public sealed record SurfaceRequest(FieldDocument Document, Field Height, int SampleLimit = 193)
{
    public Field? FindLayer(string semantic) => Height.Root.Spec.RunId is Guid id
        ? Document.Fields.FirstOrDefault(f=>f.Spec.RunId==id && f.Spec.Semantic==semantic) : null;
}

/// <summary>Providers own the whole mesh, including vertex layout. No grid assumption in the contract.</summary>
public interface ISurfaceGeometry
{
    string Id { get; }
    SurfaceMesh Build(SurfaceRequest request);
}

/// <summary>Registered per host. Unknown IDs retain their identity in the project and display a conventional grid.</summary>
public sealed class SurfaceGeometries
{
    public const string Default = "grid.nw-se";
    private readonly Dictionary<string,ISurfaceGeometry> _providers = new(StringComparer.Ordinal);
    public IEnumerable<string> Ids => _providers.Keys;
    public void Register(ISurfaceGeometry provider) => _providers.Add(provider.Id,provider);
    public ISurfaceGeometry Resolve(string id) => _providers.GetValueOrDefault(id) ?? _providers[Default];

    public SurfaceGeometries()
    {
        Register(new GridGeometry(Default,(_,_,_)=>false));
        Register(new GridGeometry("grid.ne-sw",(_,_,_)=>true));
        Register(new GridGeometry("grid.checkerboard",(_,x,y)=>((x+y)&1)!=0));
        Register(new GridGeometry("grid.mask",(mask,x,y)=>mask!=null && mask.Contains(x,y) && mask.Number(x,y)!=0));
    }
}

/// <summary>The split function receives original sample indices, including on a reduced preview.</summary>
public sealed class GridGeometry(string id,Func<Field?,int,int,bool> opposite) : ISurfaceGeometry
{
    public string Id => id;
    public SurfaceMesh Build(SurfaceRequest request)
    {
        var source=request.Height;
        if (request.SampleLimit<2 || source.Width<2 || source.Height<2 || !source.Numeric)
            throw new ArgumentException("A grid surface requires at least 2 × 2 numeric samples.");
        var mask=request.FindLayer("surface.diagonal");
        int w=Math.Min(source.Width,request.SampleLimit), h=Math.Min(source.Height,request.SampleLimit);
        var vertices=new SurfaceVertex[checked(w*h)];
        var indices=new int[checked((w-1)*(h-1)*6)];
        var domain=source.Spec.Domain;
        int next=0;
        void Triangle(int a,int b,int c)
        {
            indices[next++]=a;
            indices[next++]=b;
            indices[next++]=c;
        }
        static int Sample(int index,int count,int extent) => (int)Math.Round((double)index*(extent-1)/(count-1));
        for (int row=0;row<h;row++)
        for (int col=0;col<w;col++)
        {
            int x=Sample(col,w,source.Width), y=Sample(row,h,source.Height);
            var (wx,wz)=domain.World(x,y);
            double elevation=domain.Elevation(source.Number(x,y));
            int i=row*w+col;
            vertices[i]=new(wx,double.IsFinite(elevation) ? elevation : 0,wz,
                (double)x/(source.Width-1),(double)y/(source.Height-1));
            if (col==0 || row==0) continue;
            int nw=i-w-1, ne=i-w, sw=i-1;
            if (opposite(mask,Sample(col-1,w,source.Width),Sample(row-1,h,source.Height)))
            {
                Triangle(nw,sw,ne);
                Triangle(ne,sw,i);
            }
            else
            {
                Triangle(nw,sw,i);
                Triangle(nw,i,ne);
            }
        }
        return new(vertices,indices);
    }
}
