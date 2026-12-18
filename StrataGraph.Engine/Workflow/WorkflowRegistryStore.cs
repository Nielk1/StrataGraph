using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StrataGraph.Engine.Core;

namespace StrataGraph.Engine.Workflow;

/// <summary>One workflow available in the shared registry folder (name + optional description).</summary>
public sealed record RegisteredWorkflow(string Name, string? Description, string FilePath)
{
    /// <summary>The registry key this workflow is saved under (its file name without extension).</summary>
    public string Key => Path.GetFileNameWithoutExtension(FilePath);

    /// <summary>True when a friendly description was supplied (drives list-row visibility).</summary>
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
}

/// <summary>
/// A general location where saved workflows are pooled by <b>name</b>, so they can be referenced later
/// by name (instead of a full filepath) — by this editor's Workflows tab and, later, by the CLI runner.
/// Each registry entry is a pair of files in the registry folder:
/// <c>&lt;name&gt;.sgwf</c> (the workflow, serialized with <see cref="WorkflowSerializer"/>) and an optional
/// <c>&lt;name&gt;.meta.json</c> carrying a friendly display name and description. The folder is
/// <c>%ProgramData%\StrataGraph\Workflows</c>, falling back to a per-user location when ProgramData
/// is not writable (e.g. locked-down machines).
/// </summary>
public static class WorkflowRegistryStore
{
    public const string WorkflowExtension = ".sgwf";
    public const string MetaExtension = ".meta.json";

    /// <summary>The registry folder, creating it on first use. Falls back to a per-user location.</summary>
    public static string GetRegistryDirectory()
    {
        var forced = _registryDirectoryOverride;
        if (forced is not null)
        {
            Directory.CreateDirectory(forced);
            return forced;
        }
        var preferred = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "StrataGraph", "Workflows");
        try
        {
            Directory.CreateDirectory(preferred);
            return preferred;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            var fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "StrataGraph", "Workflows");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

    // Test seam: when set, the registry folder is this directory instead of the program-data location.
    private static string? _registryDirectoryOverride;

    /// <summary>Points the registry at a specific directory (tests only); null restores the default location.</summary>
    public static void UseRegistryDirectoryForTests(string? directory) => _registryDirectoryOverride = directory;

    /// <summary>The registry key (file name stem) for a workflow name, or null when the name is unusable.</summary>
    public static string? KeyFor(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var trimmed = name.Trim();
        foreach (var c in Path.GetInvalidFileNameChars()) trimmed = trimmed.Replace(c, '_');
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
    public static IReadOnlyList<RegisteredWorkflow> List()
    {
        var dir = GetRegistryDirectory();
        var result = new List<RegisteredWorkflow>();
        foreach (var file in Directory.EnumerateFiles(dir, "*" + WorkflowExtension))
        {
            var key = Path.GetFileNameWithoutExtension(file);
            result.Add(new RegisteredWorkflow(key, DescriptionFor(key, file), file));
        }
        return result
            .OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}