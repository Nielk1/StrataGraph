using System.Drawing;
using System.Globalization;
using System.Text.Json;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;

namespace StrataGraph.Engine.Workflow;

/// <summary>JSON (de)serialization of workflows (nodes, parameters, connections, globals).</summary>
public static class WorkflowSerializer
{
    public const string FormatId = "bzter.workflow/1";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class WorkflowDoc
    {
        public WorkflowCategory Category { get; set; }
        public string Format { get; set; } = FormatId;
        public string? Name { get; set; }
        public string? Instructions { get; set; }
        public List<GlobalDoc> Globals { get; set; } = new();
        public List<NodeDoc> Nodes { get; set; } = new();
        public List<ConnectionDoc> Connections { get; set; } = new();
    }

    private sealed class GlobalDoc
    {
        public string Name { get; set; } = "";
        public string? Description { get; set; }
        public string Type { get; set; } = "String";
        public string? Value { get; set; }
        public EditorSpec? Editor { get; set; }
    }

    private sealed class NodeDoc
    {
        public string Id { get; set; } = "";
        public string Type { get; set; } = "";
        /// <summary>For a workflow-node (sub-workflow) node: the id of the boxed workflow, resolved through the deserialize hook.</summary>
        public string? Workflow { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Width { get; set; } = 200f;
        public float Height { get; set; } = 96f;
        public float SplitRatio { get; set; } = 0.5f;
        /// <summary>Visual-only user name for the node (shown above its type name). Null when unset.</summary>
        public string? CustomName { get; set; }
        /// <summary>Visual-only: hides the node's unconnected input plugs in the editor.</summary>
        public bool HideUnconnectedPorts { get; set; }
        public string? Text { get; set; }
        public Dictionary<string, string> Params { get; set; } = new();
    }

    private sealed class ConnectionDoc
    {
        public string From { get; set; } = "";
        public string To { get; set; } = "";
        /// <summary>Editor waypoints for routing the wire (x,y pairs). Empty/absent when none.</summary>
        public List<double[]>? Points { get; set; }
    }

    public static string Serialize(Graph graph)
    {
        if (graph is null) throw new ArgumentNullException(nameof(graph));
        var doc = new WorkflowDoc
        {
            Name = graph.Name,
            Category = graph.Category,
            Instructions = string.IsNullOrWhiteSpace(graph.Instructions) ? null : graph.Instructions,
        };

        foreach (var global in graph.Globals)
            doc.Globals.Add(new GlobalDoc
            {
                Name = global.Name,
                Description = string.IsNullOrWhiteSpace(global.Description) ? null : global.Description,
                Type = TypeDisplay.Token(global.DataType),
                Value = global.Value == null ? null : ValueToText(global.Value),
                Editor = EditorSpec.From(global.Editor),
            });

        foreach (var node in graph.Nodes)
        {
            var nodeDoc = new NodeDoc
            {
                Id = node.Id,
                Type = node.Type.Id,
                X = node.Position.X,
                Y = node.Position.Y,
                Width = node.Width,
                Height = node.Height,
                SplitRatio = node.SplitRatio,
                CustomName = node.CustomName,
                HideUnconnectedPorts = node.HideUnconnectedPorts,
            };
            // A workflow-node's per-instance type is not in the registry; record the boxed workflow's id so
            // a load can re-materialize its shape through the ResolveNode hook.
            if (node.Type is IWorkflowReference reference)
                nodeDoc.Workflow = reference.ReferencedWorkflowId;
            if (node is TextNode textNode)
                nodeDoc.Text = textNode.Text;
            foreach (var spec in node.Type.Inputs)
            {
                var raw = node.GetRawValue(spec.Name);
                if (raw is not null)
                    nodeDoc.Params[spec.Name] = ValueToText(raw);
            }
            doc.Nodes.Add(nodeDoc);
        }

        foreach (var connection in graph.Connections)
        {
            var connectionDoc = new ConnectionDoc
            {
                From = connection.Source.FullName,
                To = connection.Target.FullName,
            };
            if (connection.Points.Count > 0)
                connectionDoc.Points = connection.Points
                    .Select(p => new[] { p.X, p.Y })
                    .ToList();
            doc.Connections.Add(connectionDoc);
        }

        return JsonSerializer.Serialize(doc, Options);
    }

    /// <summary>
    /// Rebuilds a graph from serialized JSON. Structural problems (an unknown node type, a missing
    /// node id, or a connection to a port that no longer exists) are reported to
    /// <paramref name="reportError"/> and skipped, so a workflow saved against an older node set
    /// still opens when a node's plugs have since changed.
    /// </summary>
    /// <param name="resolveNode">
    /// Optional hook that reconstructs node types the registry does not know — e.g. a workflow-node's
    /// per-instance type, re-materialized from the boxed workflow's id (the stored <c>Workflow</c> field).
    /// Return null to fall back to the registry (and its "unknown type" report); a non-null node replaces
    /// the registry lookup entirely. Null (the default) preserves the pre-workflow-node behaviour.
    /// </param>
    public static Graph Deserialize(string json, NodeRegistry registry, Action<string>? reportError = null, Func<string, Node?>? resolveNode = null)
    {
        return Read(json, registry, reportError, resolveNode, null);
    }

    // In-memory callers (including restricted live recipes) never consult the filesystem.
    internal static Graph Read(string json, NodeRegistry registry, Action<string>? reportError,
        Func<string, Node?>? resolveNode, Func<string, Node>? resolveWorkflow)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));
        if (registry is null) throw new ArgumentNullException(nameof(registry));

        var doc = JsonSerializer.Deserialize<WorkflowDoc>(json, Options)
                  ?? throw new InvalidWorkflowException("Workflow file is empty.");
        if (!string.Equals(doc.Format, FormatId, StringComparison.Ordinal))
            throw new InvalidWorkflowException($"Unsupported workflow format '{doc.Format}' (expected '{FormatId}').");

        var graph = new Graph { Name = doc.Name, Category = doc.Category, Instructions = doc.Instructions };

        UpgradeValueNodes(doc, registry);

        void Report(string message) => reportError?.Invoke(message);

        foreach (var nodeDoc in doc.Nodes)
        {
            if (string.IsNullOrWhiteSpace(nodeDoc.Id))
            {
                Report("A node is missing its id; it was skipped.");
                continue;
            }
            // Only an explicit Workflow reference denotes a box. A registry key can also be
            // a built-in type ID, so resolve the reference before looking up ordinary types.
            var node = nodeDoc.Workflow is { } key && resolveWorkflow != null
                ? resolveWorkflow(key)
                : resolveNode?.Invoke(nodeDoc.Workflow ?? nodeDoc.Type)
                    ?? (registry.Contains(nodeDoc.Type) ? registry.Get(nodeDoc.Type).Create() : null);
            if (node is null)
            {
                Report($"Node '{nodeDoc.Id}' has unknown type '{nodeDoc.Type}'; it was skipped.");
                continue;
            }
            node.Id = nodeDoc.Id;
            node.Position = new PointF(nodeDoc.X, nodeDoc.Y);
            node.Width = nodeDoc.Width;
            node.Height = nodeDoc.Height;
            node.SplitRatio = Math.Clamp(nodeDoc.SplitRatio, 0f, 1f);
            node.CustomName = nodeDoc.CustomName;
            node.HideUnconnectedPorts = nodeDoc.HideUnconnectedPorts;
            if (node is TextNode textNode)
                textNode.Text = nodeDoc.Text ?? string.Empty;
            graph.AddNode(node);
            foreach (var spec in node.Type.Inputs)
            {
                if (nodeDoc.Params.TryGetValue(spec.Name, out var text) && text != "null")
                    node.SetValue(spec.Name, ParseParameter(text, spec.LiteralType));
            }
        }

        // Resolve every pin before parsing old values. A stale String declaration
        // must not override an enum, numeric slot or file editor on the actual node.
        foreach (var globalDoc in doc.Globals)
        {
            if (string.IsNullOrWhiteSpace(globalDoc.Name))
                throw new InvalidWorkflowException("A global variable is missing its name.");
            var binding = graph.Binding(globalDoc.Name);
            var type = binding?.Type ?? registry.ResolveScalar(globalDoc.Type)
                ?? throw new InvalidWorkflowException($"Unknown global variable type '{globalDoc.Type}'.");
            graph.AddGlobal(new GlobalVariable
            {
                Name = globalDoc.Name,
                Description = globalDoc.Description,
                DataType = type,
                Value = globalDoc.Value is null ? null :
                    globalDoc.Value.Length == 0 && type.IsValueType ? Activator.CreateInstance(type) :
                    ParseValue(globalDoc.Value, type, allowLegacyDefault: false),
                Editor = binding?.Editor ?? globalDoc.Editor?.ToEditor(),
            });
        }

        foreach (var connectionDoc in doc.Connections)
        {
            if (!TryResolveEndpoint(connectionDoc.From, graph, out var source, expectInput: false))
            {
                Report($"Connection source '{connectionDoc.From}' was not found; the connection was skipped.");
                continue;
            }
            if (!TryResolveEndpoint(connectionDoc.To, graph, out var target, expectInput: true))
            {
                Report($"Connection target '{connectionDoc.To}' was not found; the connection was skipped.");
                continue;
            }
            var connection = graph.Connect((OutputPort)source, (InputPort)target);
            // Restore the wire's editor waypoints (if the file carried them). A file written
            // without waypoint support simply has none — the wire keeps its endpoints.
            if (connectionDoc.Points is not null)
            {
                foreach (var pair in connectionDoc.Points)
                    if (pair is { Length: >= 2 })
                        connection.Points.Add((pair[0], pair[1]));
            }
        }

        graph.Validate();
        return graph;
    }

    public static void Save(Graph graph, string path) => File.WriteAllText(path, Serialize(graph));

    /// <summary>Open a file with its registered workflow dependencies. A supplied host resolver
    /// keeps full control of custom node resolution, as in <see cref="Deserialize"/>.</summary>
    public static Graph Load(string path, NodeRegistry registry, Action<string>? reportError = null, Func<string, Node?>? resolveNode = null)
        => resolveNode != null
            ? Deserialize(File.ReadAllText(path), registry, reportError, resolveNode)
            : new WorkflowRegistryStore.FileLoader(registry, reportError).Load(path);

    private static bool TryResolveEndpoint(string? endpoint, Graph graph, out Port port, bool expectInput)
    {
        port = null!;
        if (string.IsNullOrEmpty(endpoint)) return false;
        var dot = endpoint.IndexOf('.');
        if (dot <= 0 || dot == endpoint.Length - 1) return false;
        var nodeId = endpoint[..dot];
        var portName = endpoint[(dot + 1)..];
        Node node;
        try { node = graph[nodeId]; }
        catch (NodeNotFoundException) { return false; }
        // Resolve by direction rather than through GetPort (which prefers inputs): a node may have an
        // input and an output sharing a name (e.g. a value node's "value" slot and its "value" output).
        IEnumerable<Port> candidates = expectInput
            ? node.Inputs.OfType<InputPort>()
            : node.Outputs.OfType<OutputPort>();
        port = candidates.FirstOrDefault(p => p.Name == portName);
        return port is not null;
    }

    private static string ValueToText(object? value) => value switch
    {
        null => "null",
        GlobalReference reference => reference.ToString(),
        string s => s,
        bool b => b ? "true" : "false",
        Enum e => e.ToString(),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
    };

    private static object ParseValue(string text, Type type, bool allowLegacyDefault = true)
    {
        if (type == typeof(string)) return text;
        // An Any slot carries any value; its stored text is kept verbatim (like a string slot) rather
        // than parsed — the type only ever becomes concrete at run time, when a value is connected.
        if (type == typeof(object)) return text;
        // ValueToText writes a null value as the literal "null"; read it back as null for non-string types
        // (a string global keeps its own "null" text above, so this only affects typed slots).
        if (text == "null") return type.IsValueType && Nullable.GetUnderlyingType(type) is null
            ? Activator.CreateInstance(type)
            : null;
        if (type == typeof(bool)) return bool.Parse(text);
        if (type.IsEnum) return Enum.Parse(type, text, ignoreCase: true);
        try
        {
            return ValueConvert.Change(text, type)!;
        }
        catch (OverflowException) when (allowLegacyDefault)
        {
            // A stored value that no longer fits the slot's type (e.g. a legacy negative 'auto'
            // sentinel loaded into a now-unsigned min/max) degrades to the type's default instead
            // of failing the whole load. Genuinely malformed values still throw (FormatException).
            return Activator.CreateInstance(type)!;
        }
    }

    private static object? ParseParameter(string text, Type type)
    {
        // A '$'-prefixed value is a pin to a global, regardless of the slot's data type.
        if (text.Length > 0 && text[0] == '$')
            return new GlobalReference(text[1..]);
        return ParseValue(text, type);
    }

    // Read compatibility only. The palette and all new saves use canonical IDs.
    private static void UpgradeValueNodes(WorkflowDoc doc, NodeRegistry registry)
    {
        var endpoints = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in doc.Nodes)
        {
            if (node.Workflow != null || registry.Contains(node.Type)) continue;
            if (node.Type == "file.path")
            {
                node.Type = ValueNodeRegistration.IdFor(typeof(string), new FilePathEditor())!;
                if (node.Params.Remove("path", out var value)) node.Params["value"] = value;
                endpoints[node.Id + ".path"] = node.Id + ".value";
            }
            else if (node.Type.StartsWith("value.", StringComparison.Ordinal) &&
                registry.LegacyValueId(node.Type) is { } current)
                node.Type = current;
        }
        if (endpoints.Count == 0) return;
        foreach (var edge in doc.Connections)
        {
            edge.From = endpoints.GetValueOrDefault(edge.From, edge.From);
            edge.To = endpoints.GetValueOrDefault(edge.To, edge.To);
        }
    }
}
