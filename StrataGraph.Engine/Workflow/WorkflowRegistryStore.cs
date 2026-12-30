using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StrataGraph.Engine.Core;

namespace StrataGraph.Engine.Workflow;

/// <summary>One workflow available in the shared registry folder (name + optional description).</summary>
public sealed record RegisteredWorkflow(string Name, string? Description, string FilePath, WorkflowCategory Category = WorkflowCategory.General)
{
    /// <summary>The registry key this workflow is saved under (its file name without extension).</summary>
    public string Key => Path.GetFileNameWithoutExtension(FilePath);

    /// <summary>True when a friendly description was supplied (drives list-row visibility).</summary>
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
}

/// <summary>Portable workflow pool shared by executables in the same directory.</summary>
public static class WorkflowRegistryStore
{
    public const string WorkflowExtension = ".sgwf";
    public const string MetaExtension = ".meta.json";

    public static string GetRegistryDirectory()
    {
        var dir = _registryDirectoryOverride ?? Path.Combine(AppContext.BaseDirectory, "Workflows");
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        return dir;
    }

    private static string? _registryDirectoryOverride;

    /// <summary>Points the registry at a specific directory (tests only); null restores the default location.</summary>
    public static void UseRegistryDirectoryForTests(string? directory) => _registryDirectoryOverride = directory;

    /// <summary>The registry key (file name stem) for a workflow name, or null when the name is unusable.</summary>
    public static string? KeyFor(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var trimmed = name.Trim();
        foreach (var c in Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*")) trimmed = trimmed.Replace(c, '_');
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static string MetaPath(string filePath) =>
        Path.ChangeExtension(filePath, null) + MetaExtension;

    private static string DescriptionFor(string key, string workflowPath)
    {
        var meta = MetaPath(workflowPath);
        try
        {
            if (File.Exists(meta))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(meta));
                if (doc.RootElement.TryGetProperty("description", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.String)
                    return d.GetString() ?? "";
            }
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            // A corrupt meta file must not hide the workflow itself.
        }
        return "";
    }

    /// <summary>Saves <paramref name="graph"/> into the registry under <paramref name="name"/>, replacing any prior entry.</summary>
    public static void Save(string name, Graph graph, string? description = null)
    {
        var key = KeyFor(name) ?? throw new ArgumentException("Workflow name must not be empty.", nameof(name));
        var dir = GetRegistryDirectory();
        var path = Path.Combine(dir, key + WorkflowExtension);
        WorkflowSerializer.Save(graph, path);
        WriteMeta(path, key, description);
    }

    private static void WriteMeta(string workflowPath, string key, string? description)
    {
        var meta = new { name = key, description = description ?? "" };
        File.WriteAllText(MetaPath(workflowPath), System.Text.Json.JsonSerializer.Serialize(meta));
    }

    /// <summary>Loads the registered workflow <paramref name="name"/>; null when it is not registered.</summary>
    public static Graph? Load(string name, NodeRegistry registry, Action<string>? reportIssue = null)
    {
        var key = KeyFor(name);
        if (key is null) return null;
        var path = Path.Combine(GetRegistryDirectory(), key + WorkflowExtension);
        return File.Exists(path) ? WorkflowSerializer.Load(path, registry, reportIssue) : null;
    }

    /// <summary>Box a registry entry using the same port declarations as a saved workflow reference.</summary>
    public static WorkflowNodeType Box(RegisteredWorkflow entry, NodeRegistry registry, string? parentPath = null)
        => new FileLoader(registry, null, parentPath).Resolve(entry.Key);

    // One dependency walk per open. Completed types are shared by sibling instances, while
    // only a reference to a file still being read constitutes a cycle.
    internal sealed class FileLoader(NodeRegistry registry, Action<string>? reportIssue, string? parentPath = null)
    {
        private readonly Dictionary<string, WorkflowNodeType> _types = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _active = new(StringComparer.OrdinalIgnoreCase);

        public Graph Load(string path)
        {
            path = Path.GetFullPath(path);
            if (string.Equals(parentPath, path, StringComparison.OrdinalIgnoreCase) || !_active.Add(path))
                throw new InvalidWorkflowException($"Boxed workflow cycle involving '{Path.GetFileName(path)}'.");
            try
            {
                return WorkflowSerializer.Read(File.ReadAllText(path), registry, reportIssue, null,
                    key => Resolve(key).Create());
            }
            finally { _active.Remove(path); }
        }

        public WorkflowNodeType Resolve(string key)
        {
            if (_types.TryGetValue(key, out var existing)) return existing;

            // Workflow IDs are registry keys, never paths supplied by the parent file.
            if (KeyFor(key) != key)
                throw new InvalidWorkflowException($"Invalid boxed workflow key '{key}'.");
            var path = Path.Combine(GetRegistryDirectory(), key + WorkflowExtension);
            if (!File.Exists(path))
                throw new InvalidWorkflowException($"Boxed workflow '{key}' is missing. Restore '{path}' before opening its parent.");

            var graph = Load(path);
            var inputs = graph.Globals.Select(g => new PortSpec(g.Name, g.DataType, g.Value, g.EffectiveEditor,
                string.IsNullOrWhiteSpace(g.Description) ? $"Global input '{g.Name}' of the boxed workflow." : g.Description)).ToList();
            var outputs = new List<PortSpec>();
            foreach (var node in graph.Nodes)
            {
                if (node.Type is not INamedOutputNodeType output) continue;
                var name = node.GetRawValue(output.NameParameter) as string;
                if (!string.IsNullOrWhiteSpace(name))
                    outputs.Add(PortSpec.Any(name, $"Named output '{name}' of the boxed workflow."));
            }

            // Each execution gets a fresh graph from disk, including any nested boxes.
            var template = new WorkflowNodeTemplate(key, key, DescriptionFor(key, path), inputs, outputs)
            {
                Template = () => WorkflowSerializer.Load(path, registry)
            };
            return _types[key] = new WorkflowNodeType(template);
        }
    }

    /// <summary>Deletes the registered workflow <paramref name="name"/>; false when it is not registered.</summary>
    public static bool Delete(string name)
    {
        var key = KeyFor(name);
        if (key is null) return false;
        var path = Path.Combine(GetRegistryDirectory(), key + WorkflowExtension);
        var deleted = false;
        if (File.Exists(path)) { File.Delete(path); deleted = true; }
        var meta = MetaPath(path);
        if (File.Exists(meta)) { File.Delete(meta); deleted = true; }
        return deleted;
    }

    /// <summary>Lists the registry contents: every <c>*.sgwf</c> file, with its meta description when present.</summary>
    public static IReadOnlyList<RegisteredWorkflow> List(WorkflowCategory? category = null)
    {
        var dir = GetRegistryDirectory();
        var result = new List<RegisteredWorkflow>();
        foreach (var file in Directory.EnumerateFiles(dir, "*" + WorkflowExtension))
        {
            var key = Path.GetFileNameWithoutExtension(file);
            var kind = WorkflowCategory.General;
            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(file));
                if (json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                    json.RootElement.TryGetProperty("Category", out var property))
                    Enum.TryParse(property.ToString(), true, out kind);
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                // Keep invalid entries visible for repair without blocking all other workflows.
            }
            if (category == null || category == kind)
                result.Add(new RegisteredWorkflow(key, DescriptionFor(key, file), file, kind));
        }
        return result
            .OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}