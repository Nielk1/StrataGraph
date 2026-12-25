using System.Text.Json;

namespace StrataGraph.Documents;

/// <summary>Immutable blob generations. Publish the manifest last, so an interrupted save leaves a usable project.</summary>
public static class ProjectStore
{
    private sealed record Manifest(int Version, Guid Generation, bool Terrain, Descriptor[] Fields, DocumentRun[]? Runs = null);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static string DirectoryFor(string path, Guid generation) =>
        Path.GetFullPath(path) + ".data" + Path.DirectorySeparatorChar + generation.ToString("N");
    private static string Blob(string folder, Guid id) => Path.Combine(folder, id.ToString("N") + ".bin");
    private static Manifest Read(string path)
    {
        var m = JsonSerializer.Deserialize<Manifest>(File.ReadAllBytes(path), Json);
        if (m is not { Version: 1 or 2 or 3, Fields: not null } || m.Generation == Guid.Empty)
            throw new InvalidDataException("Invalid or unsupported StrataGraph project.");
        return m;
    }
    public static void Save(FieldDocument doc, string path)
    {
        doc.Idle();
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException();
        var old = File.Exists(path) ? Read(path) : null;
        var m = new Manifest(3, Guid.NewGuid(), doc.HasTerrain, doc.Items.Select(f => f.Spec).ToArray(), doc.Jobs.ToArray());
        var folder = DirectoryFor(path, m.Generation);
        Directory.CreateDirectory(folder);
        foreach (var field in doc.Items.Where(f => !f.Live))
        {
            using var stream = File.Create(Blob(folder, field.Spec.Id));
            Samples.Codec(field.Spec.Format).Save(stream, field.Data);
        }
        foreach (var job in doc.Jobs.Where(j => j.Terrain))
            File.WriteAllBytes(Path.Combine(folder, $"{job.Id:N}.ter"), job.Template!);
        var temp = path + "." + m.Generation.ToString("N") + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(m, Json));
        File.Move(temp, path, true);
        doc.Saved();

        // Only retire known blobs, never recursively delete a user-selected directory.
        if (old == null) return;
        try
        {
            var previous = DirectoryFor(path, old.Generation);
            foreach (var f in old.Fields) File.Delete(Blob(previous, f.Id));
            if (old.Version == 1 && old.Terrain) File.Delete(Path.Combine(previous, "source.ter"));
            foreach (var job in old.Runs ?? [])
                if (job.Terrain) File.Delete(Path.Combine(previous, $"{job.Id:N}.ter"));
            Directory.Delete(previous);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static FieldDocument Load(string path)
    {
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException();
        var m = Read(path);
        var folder = DirectoryFor(path, m.Generation);
        var doc = new FieldDocument();
        DocumentRun? legacy = null;
        if (m.Version == 1 && m.Terrain)
        {
            var bytes = File.ReadAllBytes(Path.Combine(folder, "source.ter"));
            var map = Bz2TerFile.TerFileBase.Read(bytes);
            legacy = new DocumentRun(Guid.NewGuid(),"Original TER",
                [Scalar.From("version",(int)map.Version),Scalar.From("width",map.Width),Scalar.From("height",map.Height)],true)
                { Template=bytes };
            doc.Jobs.Add(legacy);
        }
        foreach (var job in m.Runs ?? [])
        {
            if (job.Id == Guid.Empty || doc.Jobs.Any(j => j.Id == job.Id)) throw new InvalidDataException("Duplicate job ID.");
            if (job.Terrain) job.Template = File.ReadAllBytes(Path.Combine(folder,$"{job.Id:N}.ter"));
            doc.Jobs.Add(job);
        }
        var fields = new Dictionary<Guid, Field>();
        var paths = new HashSet<string>();
        foreach (var descriptor in m.Fields)
        {
            var spec = descriptor;
            if (legacy != null && spec.TerSlot != null)
            {
                double scale = int.Parse(legacy.Value("version")!) < 4 ? 8 : 2;
                var d = spec.Domain;
                spec = spec with { RunId=legacy.Id, Domain=d with { X=d.X*scale,Z=d.Z*scale,Dx=d.Dx*scale,Dz=d.Dz*scale,Granularity=scale == 8 ? 0.1 : 1 } };
            }
            if (spec.RunId != null && !doc.Jobs.Any(j => j.Id == spec.RunId)) throw new InvalidDataException("Missing field group.");
            Array? data = null;
            Field? source = null;
            Field[]? inputs = null;
            if (spec.Recipe is { } recipe)
                inputs = recipe.Sources.Select(id=>fields.TryGetValue(id,out var f) ? f :
                    throw new InvalidDataException("Missing or circular live field dependency.")).ToArray();
            else if (spec.Derived is { } q) source = fields.GetValueOrDefault(q.Source);
            else
            {
                using var stream = File.OpenRead(Blob(folder, spec.Id));
                data = Samples.Codec(spec.Format).Load(stream, spec.Width, spec.Height);
            }
            if (m.Version == 1 && source != null) spec = spec with { Domain=source.Spec.Domain };
            var field = new Field(spec, data, source, inputs);
            if (!fields.TryAdd(spec.Id, field) || !paths.Add(field.Path))
                throw new InvalidDataException("Duplicate resource.");
            doc.Items.Add(field);
        }
        return doc;
    }
}
