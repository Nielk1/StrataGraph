using Bz2TerFile;

namespace StrataGraph.Engine.Tests.Battlezone;

/// <summary>Small, deterministic, asymmetric inputs. No external maps or working-directory assumptions.</summary>
public sealed class TerrainFixtures : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("stratagraph-maps-");
    public string Integer { get; }
    public string OtherSize { get; }
    public string Floating { get; }

    public TerrainFixtures()
    {
        Integer = Write("integer",new BZ2TerFile(3,0,0,16,24));
        OtherSize = Write("other",new BZ2TerFile(3,0,0,24,16));
        Floating = Write("floating",new BZCCTerFile(5,0,0,32,48));
    }

    private string Write(string name, TerFileBase map)
    {
        for (int y=0; y<map.Height; y++)
        for (int x=0; x<map.Width; x++)
        {
            int h = x*x - 3*y + (x*y % 7)*5;
            if (map is BZ2TerFile low) low.HeightMap[y,x]=(short)h;
            if (map is BZCCTerFile high) high.HeightMap[y,x]=h + (x%2 == 0 ? .25f : .75f);
            map.ColorMap[y,x]=new Color24((byte)x,(byte)y,127);
            for (int layer=0; layer<3; layer++) map.Alpha[layer][y,x]=(byte)(x+2*y+layer);
        }
        for (int y=0; y<map.Height/map.CLUSTER_SIZE; y++)
        for (int x=0; x<map.Width/map.CLUSTER_SIZE; x++)
            map.Info[y,x]=(uint)(0x1234 + 16*y + x);
        var path = Path.Combine(_dir.FullName,name+".ter");
        map.Write(path);
        return path;
    }
    public void Dispose() => _dir.Delete(true);
}
