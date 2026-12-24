using System.Text.Json;

namespace StrataGraph.Documents;

/// <summary>Immutable blob generations. Publish the manifest last, so an interrupted save leaves a usable project.</summary>
public static class ProjectStore
{
    private sealed record Manifest(int Version, Guid Generation, bool Terrain, Descriptor[] Fields);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static string DirectoryFor(string path, Guid generation) =>
        Path.GetFullPath(path) + ".data" + Path.DirectorySeparatorChar + generation.ToString("N");
    private static string Blob(string folder, Guid id) => Path.Combine(folder, id.ToString("N") + ".bin");
    private static Manifest Read(string path)
    {
        var m = JsonSerializer.Deserialize<Manifest>(File.ReadAllBytes(path), Json);
        if (m is not { Version: 1, Fields.Length: > 0 } || m.Generation == Guid.Empty)
            throw new InvalidDataException("Invalid or unsupported StrataGraph project.");
        return m;
    }
    public static void Save(FieldDocument doc, string path)
    {
        doc.Idle();
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException();
        if (doc.Items.Count == 0) throw new InvalidOperationException("Add a field first.");
        var old = File.Exists(path) ? Read(path) : null;
        var m = new Manifest(1, Guid.NewGuid(), doc.HasTerrain, doc.Items.Select(f => f.Spec).ToArray());
        var folder = DirectoryFor(path, m.Generation);
        Directory.CreateDirectory(folder);
        foreach (var field in doc.Items.Where(f => f.Spec.Derived == null))
        {
            using var stream = File.Create(Blob(folder, field.Spec.Id));
            Samples.Codec(field.Spec.Format).Save(stream, field.Data);
        }
        if (doc.OriginalTer != null) File.WriteAllBytes(Path.Combine(folder, "source.ter"), doc.OriginalTer);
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
            if (old.Terrain) File.Delete(Path.Combine(previous, "source.ter"));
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
        if (m.Terrain) doc.OriginalTer = File.ReadAllBytes(Path.Combine(folder, "source.ter"));
        var fields = new Dictionary<Guid, Field>();
        var paths = new HashSet<string>();
        foreach (var spec in m.Fields)
        {
            Array? data = null;
            Field? source = null;
            if (spec.Derived is { } q) source = fields.GetValueOrDefault(q.Source);
            else
            {
                using var stream = File.OpenRead(Blob(folder, spec.Id));
                data = Samples.Codec(spec.Format).Load(stream, spec.Width, spec.Height);
            }
            var field = new Field(spec, data, source);
            if (!fields.TryAdd(spec.Id, field) || !paths.Add(field.Path))
                throw new InvalidDataException("Duplicate resource.");
            doc.Items.Add(field);
        }
        return doc;
    }
}
