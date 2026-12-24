using Bz2TerFile;
using StrataGraph.Engine.Nodes.Battlezone;
using StrataGraph.Engine.Types;
using RGB = StrataGraph.Engine.Types.Vector3D<byte>;

namespace StrataGraph.Documents;

/// <summary>The editor uses the same slots and Y orientation as the engine's TER Import node.</summary>
public static class TerrainProfile
{
    private static readonly Dictionary<string, CellType> Flags = new()
    {
        ["cliff"] = CellType.Cliff, ["water"] = CellType.Water, ["building"] = CellType.Building,
        ["lava"] = CellType.Lava, ["sloped"] = CellType.Sloped
    };

    public static FieldDocument Import(byte[] bytes)
    {
        var doc = new FieldDocument { OriginalTer = (byte[])bytes.Clone() };
        var ter = TerFileBase.Read(bytes);
        if (ter.Width < 1 || ter.Height < 1 || ter.Width % ter.CLUSTER_SIZE != 0 || ter.Height % ter.CLUSTER_SIZE != 0)
            throw new InvalidDataException("Invalid terrain grid.");
        int size = ter.CLUSTER_SIZE;
        var vertices = new Domain("Vertices", ter.GridMinX, ter.GridMaxZ-1, 1, -1);
        var clusters = new Domain("Clusters", vertices.X + (size-1)*.5, vertices.Z - (size-1)*.5, size, -size);
        foreach (var (key, value) in TerImportNode.BuildOutputs(ter))
        {
            if (value is null || (ter.Version == 0 && Flags.ContainsKey(key))) continue;
            var data = Samples.Copy(value);
            bool cluster = data.GetLength(1) != ter.Width;
            string group = cluster ? "Clusters" : Flags.ContainsKey(key) ? "Flags" : "Terrain";
            var semantic = key.StartsWith("height") ? "core.elevation" : key == "color" ? "core.color" :
                key.StartsWith("alpha") ? "core.opacity" : key.StartsWith("layer") ? "core.material-index" : "battlezone." + key;
            var spec = new Descriptor(Guid.NewGuid(), group, key, semantic, cluster ? clusters : vertices,
                data.GetLength(1), data.GetLength(0), Samples.Codec(data.GetType().GetElementType()!).Name, TerSlot: key);
            doc.Items.Add(new Field(spec, data));
        }
        doc.Imported();
        return doc;
    }

    public static byte[] Export(FieldDocument doc)
    {
        doc.Idle();
        var original = doc.OriginalTer ?? throw new InvalidOperationException("This project has no source terrain.");
        var ter = TerFileBase.Read(original);
        var baseline = ter.WriteToBytes();
        var slots = doc.Items.Where(f => f.Spec.TerSlot != null).ToDictionary(f => f.Spec.TerSlot!);
        T[,] Grid<T>(string key, bool cluster = false)
        {
            var field = slots[key];
            int size = cluster ? ter.CLUSTER_SIZE : 1;
            if (field.Width != ter.Width/size || field.Height != ter.Height/size || field.Data is not T[,] grid)
                throw new InvalidDataException($"Invalid TER binding for {key}.");
            return grid;
        }
        void Flip<T>(string key, T[,] target)
        {
            var source = Grid<T>(key);
            for (int y = 0; y < ter.Height; y++)
                Array.Copy(source, y*ter.Width, target, (ter.Height-1-y)*ter.Width, ter.Width);
        }
        if (ter is BZ2TerFile bz)
        {
            Flip("height16", bz.HeightMap);
            Flip("normal", bz.NormalMap);
        }
        else Flip("height32", ((BZCCTerFile)ter).HeightMap);
        for (int i = 0; i < 3; i++) Flip($"alpha{i+1}", ter.Alpha[i]);
        var rgb = Grid<RGB>("color");
        for (int y = 0; y < ter.Height; y++)
            for (int x = 0; x < ter.Width; x++)
            {
                var c = rgb[ter.Height-1-y,x];
                ter.ColorMap[y,x] = new Color24(c.X,c.Y,c.Z);
            }
        if (ter.Version > 0)
            foreach (var (key, flag) in Flags)
            {
                var mask = Grid<bool>(key);
                for (int y = 0; y < ter.Height; y++)
                    for (int x = 0; x < ter.Width; x++)
                        ter.Cell[y,x] = mask[ter.Height-1-y,x] ? ter.Cell[y,x] | flag : ter.Cell[y,x] & ~flag;
            }
        for (int i = 0; i < 4; i++)
        {
            var indices = Grid<UInt4>($"layer{i}", true);
            var modes = ter.Version >= 6 ? Grid<UVMode>($"uvMode{i}", true) : null;
            var sym = ter.Version >= 6 ? Grid<TileSymmetry>($"symmetry{i}", true) : null;
            var scale = ter.Version >= 6 ? Grid<TileScale>($"scale{i}", true) : null;
            for (int y = 0; y < indices.GetLength(0); y++)
                for (int x = 0; x < indices.GetLength(1); x++)
                {
                    int row = indices.GetLength(0)-1-y, shift = 4*i;
                    ter.Info[y,x] = (ter.Info[y,x] & ~(15u << shift)) | ((uint)indices[row,x].Value << shift);
                    if (modes != null)
                        ter.LayerConfig[i][y,x] = (byte)(((int)modes[row,x] << 6) | ((int)sym![row,x] << 3) | (int)scale![row,x]);
                }
        }
        var bytes = ter.WriteToBytes();
        if (bytes.AsSpan().SequenceEqual(baseline)) return (byte[])original.Clone();
        if (ter.Version < 3)
        {
            // Legacy clusters have fixed offsets. Keep unused alpha, build bytes, high tile
            // nibbles and untouched duplicate edge samples exactly as supplied.
            int start = ter.Version == 0 ? 0 : 16;
            int stride = ter.Version switch { 0 => 254, 1 => 279, _ => 280 };
            if (bytes.Length != original.Length) throw new InvalidDataException("Unexpected legacy TER length.");
            for (int i = start; i < bytes.Length; i++)
            {
                int offset = (i-start) % stride;
                if (offset is >= 250 and <= 253) bytes[i] |= (byte)(original[i] & 0xf0);
                else if (offset < 50)
                {
                    int pair = i - (offset & 1);
                    if (bytes.AsSpan(pair,2).SequenceEqual(baseline.AsSpan(pair,2)))
                        original.AsSpan(pair,2).CopyTo(bytes.AsSpan(pair,2));
                    i++;
                }
                else if (baseline[i] == bytes[i]) bytes[i] = original[i];
            }
        }
        return bytes;
    }
}
