using System.Globalization;
using System.Runtime.InteropServices;
using StrataGraph.Engine.Types;
using RGB = StrataGraph.Engine.Types.Vector3D<byte>;

namespace StrataGraph.Documents;

/// <summary>Origin is sample [0,0]. Signed spacing allows a top-first array in a Z-up map.</summary>
public sealed record Domain(string Name, double X = 0, double Z = 0, double Dx = 1, double Dz = 1, double Granularity = 1, double ColumnStride = 1)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public double VertexSpacing => Math.Abs(Dx)/ColumnStride;
    internal Domain Resample(double sx,double sz) => this with {
        X=X+(sx-1)*Dx*.5, Z=Z+(sz-1)*Dz*.5,
        Dx=Dx*sx, Dz=Dz*sz, ColumnStride=ColumnStride*sx
    };
    public double Elevation(double sample) => sample * Granularity;
    public (double X, double Z) World(int x, int y) => (X + x * Dx, Z + y * Dz);
    public (int X, int Y) Nearest(double x, double z) =>
        ((int)Math.Floor((x - X) / Dx + .5), (int)Math.Floor((z - Z) / Dz + .5));
}

public sealed record Quantization(Guid Source, int Levels, double Minimum, double Step)
{
    public double Map(double value) => Engine.Nodes.QuantizedGrid.Map(value,Levels,Minimum,Step);
}

public sealed record Descriptor(Guid Id, string Group, string Name, string Semantic, Domain Domain,
    int Width, int Height, string Format, bool Reference = false, Quantization? Derived = null, string? Binding = null, Guid? RunId = null, LiveRecipe? Recipe = null,
    string Topology = SurfaceGeometries.Default, string Material = "");

public sealed class Field
{
    private Array? _data;
    public IReadOnlyList<Field> Sources { get; }
    public bool Live => Sources.Count != 0;
    public Field Root => Live ? Sources[0].Root : this;
    public Scalar[] Parameters => Spec.Derived is { } q ?
        [Scalar.From("Levels",q.Levels),Scalar.From("Minimum",q.Minimum),Scalar.From("Step",q.Step)] :
        Spec.Recipe?.Parameters() ?? [];

    private long _cached = -1;
    internal Field(Descriptor spec, Array? data, Field? source = null, Field[]? inputs = null)
    {
        Spec = spec;
        ElementType = Samples.Codec(spec.Format).Type;
        _data = data;
        Sources = inputs ?? (source == null ? [] : [source]);
        var d = spec.Domain;
        if (spec.Id == Guid.Empty || string.IsNullOrWhiteSpace(spec.Name) || string.IsNullOrWhiteSpace(spec.Group)
            || spec.Width <= 0 || spec.Height <= 0 || d is null || !double.IsFinite(d.ColumnStride) || d.ColumnStride <= 0 || d.Dx == 0 || d.Dz == 0 || !double.IsFinite(d.Granularity) || d.Granularity <= 0
            || !double.IsFinite(d.X + d.Z + d.Dx + d.Dz))
            throw new InvalidDataException("Invalid field descriptor.");
        if (spec.Recipe is { } recipe)
        {
            if (spec.Derived != null || Sources.Count == 0 || !Sources.Select(f=>f.Spec.Id).SequenceEqual(recipe.Sources)
                || Sources[0].Spec.Domain != d || Sources[0].Width != Width || Sources[0].Height != Height)
                throw new InvalidDataException("Invalid workflow field or missing source.");
            _ = Data;
        }
        else if (spec.Derived is { } q)
        {
            if (source == null || source.Spec.Id != q.Source || !source.Numeric || q.Levels < 2 || q.Step <= 0
                || !double.IsFinite(q.Minimum) || !double.IsFinite(q.Minimum + q.Step * (q.Levels - 1))
                || source.Width != Width || source.Height != Height || spec.Format != "f64" || d != source.Spec.Domain)
                throw new InvalidDataException("Invalid quantized field or missing source.");
        }
        else if (data is null || data.Rank != 2 || data.GetLength(0) != Height || data.GetLength(1) != Width ||
                 data.GetType().GetElementType() != ElementType) throw new InvalidDataException("Invalid field layout.");
    }

    public Descriptor Spec { get; internal set; }
    public int Width => Spec.Width;
    public int Height => Spec.Height;
    public Type ElementType { get; }
    public bool Numeric => ElementType != typeof(RGB) && ElementType != typeof(bool) && !ElementType.IsEnum;
    public bool Editable => !Spec.Reference && !Live;
    // One change stamp is shared across the dependency DAG. Memoization avoids visiting
    // each path again for every pixel of a displayed field.
    private static long _clock;
    private long _stamp, _checkedAt = -1, _revision;
    internal void Touch() => _stamp = Interlocked.Increment(ref _clock);
    public long Revision
    {
        get
        {
            if (!Live) return _stamp;
            long now = Interlocked.Read(ref _clock);
            if (_checkedAt != now)
            {
                _revision = _stamp;
                foreach (var source in Sources) _revision = Math.Max(_revision,source.Revision);
                _checkedAt = now;
            }
            return _revision;
        }
    }
    public string Path => $"{Spec.Group}/{Spec.Name}";
    public override string ToString() => Path + (Spec.Reference ? "  [ref]" : Live ? "  [live]" : "");

    internal Array Data
    {
        get
        {
            if (Live && _cached != Revision && Spec.Recipe is { } recipe)
            {
                var data = recipe.Evaluate(Sources);
                if (data.GetType().GetElementType()!=ElementType || data.GetLength(0)!=Height || data.GetLength(1)!=Width)
                    throw new InvalidDataException($"Live graph changed the type or dimensions of {Path}.");
                _data = data;
                _cached = Revision;
            }
            else if (Live && _cached != Revision)
            {
                var result = new double[Height, Width];
                for (int y = 0; y < Height; y++)
                    for (int x = 0; x < Width; x++)
                        result[y, x] = Spec.Derived!.Map(Sources[0].Number(x, y));
                _data = result;
                _cached = Revision;
            }
            return _data!;
        }
    }

    public object this[int x, int y] => Data switch
    {
        float[,] a => a[y,x], double[,] a => a[y,x], short[,] a when ElementType == typeof(short) => a[y,x], byte[,] a when ElementType == typeof(byte) => a[y,x],
        bool[,] a => a[y,x], RGB[,] a => a[y,x], UInt4[,] a => a[y,x], var a => a.GetValue(y,x)!
    };
    public double Number(int x, int y) => Data switch
    {
        float[,] a => a[y,x], double[,] a => a[y,x], short[,] a when ElementType == typeof(short) => a[y,x], byte[,] a when ElementType == typeof(byte) => a[y,x],
        bool[,] a => a[y,x] ? 1 : 0, UInt4[,] a => a[y,x].Value, _ => Samples.Number(this[x,y])
    };
    public bool Contains(int x, int y) => (uint)x < Width && (uint)y < Height;
    public Array Snapshot() => (Array)Data.Clone();
    public IPlugField2D<T> Read<T>() => new PlugAdapter2D<T>((T[,])Data);
}

/// <summary>Only these fixed-size, reference-free layouts may appear in a project.</summary>
public static class Samples
{
    internal abstract class Layout(string name, Type type)
    {
        public string Name => name;
        public Type Type => type;
        public abstract Array Load(Stream stream, int w, int h);
        public abstract void Save(Stream stream, Array data);
        public abstract Array Copy(object value);
    }

    private sealed class Layout<T>(string name) : Layout(name, typeof(T)) where T : unmanaged
    {
        private static Span<byte> Bytes(T[,] data) =>
            MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref data[0, 0], data.Length));

        public override void Save(Stream stream, Array data) => stream.Write(Bytes((T[,])data));
        public override Array Load(Stream stream, int w, int h)
        {
            if (w <= 0 || h <= 0 || checked((long)w * h * System.Runtime.CompilerServices.Unsafe.SizeOf<T>()) != stream.Length)
                throw new InvalidDataException($"Unexpected {Name} blob length.");
            var data = new T[h, w];
            var bytes = Bytes(data);
            stream.ReadExactly(bytes);
            int max = Name switch { "bool" => 1, "u4" => 15, "uv" => 3, "scale" or "sym" => 7, _ => 255 };
            if (max < 255)
                foreach (byte b in bytes)
                    if (b > max) throw new InvalidDataException($"Invalid {Name} sample.");
            return data;
        }

        public override Array Copy(object value)
        {
            if (value is T[,] array) return (Array)array.Clone();
            var plug = (IPlugField2D<T>)value;
            var copy = new T[plug.Rows, plug.Cols];
            for (int y = 0; y < plug.Rows; y++)
                for (int x = 0; x < plug.Cols; x++) copy[y, x] = plug[y, x];
            return copy;
        }
    }

    private static readonly Layout[] Layouts = [
        new Layout<float>("f32"), new Layout<double>("f64"), new Layout<byte>("u8"), new Layout<sbyte>("i8"),
        new Layout<short>("i16"), new Layout<ushort>("u16"), new Layout<int>("i32"), new Layout<uint>("u32"),
        new Layout<bool>("bool"), new Layout<UInt4>("u4"), new Layout<RGB>("rgb24"),
        new Layout<UVMode>("uv"), new Layout<TileScale>("scale"), new Layout<TileSymmetry>("sym")
    ];
    internal static Layout Codec(string name) => Layouts.FirstOrDefault(l => l.Name == name)
        ?? throw new NotSupportedException($"Unsupported layout {name}.");
    internal static Layout Codec(Type type) => Layouts.FirstOrDefault(l => l.Type == type)
        ?? throw new NotSupportedException($"Unsupported element {type}.");
    public static Array Copy(object value) =>
        PlugField.TryShape(value, out var rank, out var type) && rank == 2 ? Codec(type!).Copy(value)
            : throw new InvalidDataException("Expected a 2D field or array.");

    public static string Format(object value) => value is RGB c ? $"#{c.X:X2}{c.Y:X2}{c.Z:X2}" :
        Convert.ToString(value, CultureInfo.InvariantCulture)!;
    public static double Number(object value) => value switch
    {
        RGB c => .2126 * c.X + .7152 * c.Y + .0722 * c.Z,
        UInt4 u => u.Value,
        _ => Convert.ToDouble(value, CultureInfo.InvariantCulture)
    };
    public static object Parse(Type type, string text)
    {
        text = text.Trim();
        if (type == typeof(RGB))
        {
            var bytes = Convert.FromHexString(text.TrimStart('#'));
            if (bytes.Length != 3) throw new FormatException("Use #RRGGBB.");
            return new RGB(bytes[0], bytes[1], bytes[2]);
        }
        if (type == typeof(UInt4)) return new UInt4(byte.Parse(text, CultureInfo.InvariantCulture));
        if (type == typeof(bool)) return text switch { "1" => true, "0" => false, _ => bool.Parse(text) };
        if (type.IsEnum)
        {
            var e = Enum.Parse(type, text, true);
            if (!Enum.IsDefined(type, e)) throw new FormatException("Choose a defined enum value.");
            return e;
        }
        var result = Convert.ChangeType(text, type, CultureInfo.InvariantCulture)!;
        if (!double.IsFinite(Number(result))) throw new FormatException("Enter a finite value.");
        return result;
    }

    public static object ConvertNumber(Type type, double value)
    {
        if (!double.IsFinite(value)) throw new ArithmeticException("Non-finite brush value.");
        if (type == typeof(UInt4)) return new UInt4((byte)Math.Clamp(Math.Round(value), 0, 15));
        if (type == typeof(float)) return (float)Math.Clamp(value, float.MinValue, float.MaxValue);
        if (type == typeof(double)) return value;
        double min = Number(type.GetField("MinValue")!.GetValue(null)!);
        double max = Number(type.GetField("MaxValue")!.GetValue(null)!);
        return Convert.ChangeType(Math.Clamp(value, min, max), type, CultureInfo.InvariantCulture);
    }
}
