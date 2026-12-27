using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StrataGraph.Documents;
using StrataGraph.Engine.Types;

namespace StrataGraph.Editor;

/// <summary>CPU preview of the four TER material slots. Optional numbered PNGs replace the ID palette.
/// Projection and blending are illustrative, independent of the on-disk enum codec.</summary>
internal sealed class TerrainMaterial : ISurfaceMaterial, ITextureFolder
{
    public string Id => "battlezone.ter";
    public string FolderPrompt => "Choose the folder with 0.png through 15.png";
    private sealed record Tile(int W,int H,int[] Pixels)
    {
        public int At(double u, double v) => Pixels[(int)((v-Math.Floor(v))*H)%H*W+(int)((u-Math.Floor(u))*W)%W] & 0xffffff;
    }
    private Tile?[] _tiles = new Tile?[16];
    public int Load(string directory)
    {
        var tiles = new Tile?[16];
        for (int i = 0; i < tiles.Length; i++)
        {
            string path = Path.Combine(directory,$"{i}.png");
            if (!File.Exists(path)) continue;
            using var stream = File.OpenRead(path);
            var frame = BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            var image = new FormatConvertedBitmap(frame,PixelFormats.Bgr32,null,0);
            int w = image.PixelWidth, h = image.PixelHeight;
            var pixels = new int[checked(w*h)];
            image.CopyPixels(pixels,w*4,0);
            tiles[i] = new Tile(w,h,pixels);
        }
        _tiles = tiles;
        return tiles.Count(t => t != null);
    }

    private static readonly double[] Factors = [1,1.5,2,4,8,.25,.5,.75];
    public Func<double,double,int>? CreateSampler(FieldDocument doc,Guid runId)
    {
        var slots = doc.Fields.Where(f => f.Spec.Binding != null && f.Spec.RunId == runId).ToDictionary(f => f.Spec.Binding!,StringComparer.OrdinalIgnoreCase);
        var height = slots.GetValueOrDefault("height32") ?? slots.GetValueOrDefault("height16");
        var ids = Enumerable.Range(0,4).Where(i=>slots.ContainsKey($"layer{i}")).ToArray();
        if (height == null || ids.Length == 0) return null;
        // A workflow may omit or remap any output. Reject incompatible channels before
        // creating a sampler, so the viewport can still display the active raster.
        var first = slots[$"layer{ids[0]}"];
        bool Compatible<T>(string key, Field grid) => !slots.TryGetValue(key,out var channel) ||
            channel.ElementType==typeof(T) && channel.Width==grid.Width && channel.Height==grid.Height &&
            channel.Spec.Domain==grid.Spec.Domain;
        if (!height.Numeric || ids.Any(i=>!Compatible<UInt4>($"layer{i}",first) ||
            !Compatible<byte>($"alpha{i}",height) || !Compatible<UVMode>($"uvMode{i}",first) ||
            !Compatible<TileSymmetry>($"symmetry{i}",first) || !Compatible<TileScale>($"scale{i}",first))) return null;
        var cluster = first.Spec.Domain;
        var layers = ids.Select(i => (
            Id: slots[$"layer{i}"].Read<UInt4>(), Alpha: slots.GetValueOrDefault($"alpha{i}")?.Read<byte>(),
            Uv: slots.GetValueOrDefault($"uvMode{i}")?.Read<UVMode>(),
            Sym: slots.GetValueOrDefault($"symmetry{i}")?.Read<TileSymmetry>(),
            Scale: slots.GetValueOrDefault($"scale{i}")?.Read<TileScale>())).ToArray();

        return (wx,wz) =>
        {
            var (x,y) = height.Spec.Domain.Nearest(wx,wz);
            if (!height.Contains(x,y)) return 0x323A42;
            var (cx,cy) = cluster.Nearest(wx,wz);
            if (!first.Contains(cx,cy)) return 0x323A42;
            int result = 0;
            foreach (var layer in layers)
            {
                double opacity = (layer.Alpha?[y,x] ?? 255)/255d;
                if (opacity == 0) continue;
                int id = layer.Id[cy,cx].Value;
                int color = Palette.Id(id);
                if (_tiles[id] is { } tile)
                {
                    double factor = Factors[(int)(layer.Scale?[cy,cx] ?? TileScale.One)] / cluster.Dx;
                    int sym = (int)(layer.Sym?[cy,cx] ?? TileSymmetry.Identity);
                    int Sample(double u,double v)
                    {
                        if ((sym & 4) != 0) u = -u;
                        for (int i = 0; i < (sym&3); i++) (u,v) = (-v,u);
                        return tile.At(u,v);
                    }
                    double u = wx*factor, v = -wz*factor;
                    var mode = layer.Uv?[cy,cx] ?? UVMode.Planar;
                    color = Sample(u,v);
                    if (mode == UVMode.AntiTiling)
                    {
                        double t = .5+.5*Math.Sin(u*2.31+Math.Cos(v*3.46));
                        color = Palette.Mix(color,Sample(-v+.37,u+.59),t);
                    }
                    if (mode is UVMode.WallLock or UVMode.Triplanar)
                    {
                        double z = height.Spec.Domain.Elevation(height.Number(x,y));
                        double dx = Math.Abs((height.Spec.Domain.Elevation(height.Number(Math.Min(height.Width-1,x+1),y))-z)/height.Spec.Domain.Dx);
                        double dy = Math.Abs((height.Spec.Domain.Elevation(height.Number(x,Math.Min(height.Height-1,y+1)))-z)/height.Spec.Domain.Dz);
                        int side = Palette.Mix(Sample(u,-z*factor),Sample(v,-z*factor),dx/Math.Max(.00001,dx+dy));
                        color = mode == UVMode.WallLock ? side : Palette.Mix(color,side,(dx+dy)/(1+dx+dy));
                    }
                }
                result = Palette.Mix(result,color,opacity);
            }
            return result;
        };
    }
}
