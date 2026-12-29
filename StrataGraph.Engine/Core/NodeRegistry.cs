namespace StrataGraph.Engine.Core;

/// <summary>The catalog of node types available to a workflow (id -> type).</summary>
public sealed class NodeRegistry
{
    private readonly Dictionary<string, NodeType> _types = new(StringComparer.Ordinal);

    public NodeRegistry() { }

    public NodeRegistry(IEnumerable<NodeType> types)
    {
        foreach (var type in types)
            Register(type);
    }

    private Dictionary<string, Type>? _scalarNames;

    // Both the stable token and the old CLR name are accepted, but never guess
    // between two plugins that supplied the same unqualified name.
    internal Type? ResolveScalar(string name)
    {
        if (_scalarNames == null)
        {
            var types = new HashSet<Type>(ScalarTypes.BuiltIns);
            foreach (var node in All)
                foreach (var port in node.Inputs.Concat(node.Outputs))
                    NodeRegistration.FlattenTypes(types, port.DataType);
            var scalars = types.Where(ValueEditors.Supports).ToArray();
            var names = scalars.GroupBy(t => t.Name, StringComparer.Ordinal)
                .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
            foreach (var t in scalars) names[TypeDisplay.Token(t)] = t;
            _scalarNames = names;
        }
        return _scalarNames.GetValueOrDefault(name);
    }

    internal string? LegacyValueId(string id)
    {
        // Earlier Value nodes used a mix of C# keywords and CLR short names.
        if (id == "value.int") return "value." + TypeDisplay.Id(typeof(int));
        if (id == "value.float") return "value." + TypeDisplay.Id(typeof(float));
        if (id == "value.double") return "value." + TypeDisplay.Id(typeof(double));
        var matches = All.Where(n => n.Id.StartsWith("value.", StringComparison.Ordinal)
            && n.Inputs.Count == 1 && "value." + n.Inputs[0].DataType.Name.ToLowerInvariant() == id
            && n.Id == "value." + TypeDisplay.Id(n.Inputs[0].DataType)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].Id : null;
    }

    public int Count => _types.Count;

    /// <summary>Registers a node type; throws when its id is already taken.</summary>
    public void Register(NodeType type)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        _scalarNames = null;
        if (!_types.TryAdd(type.Id, type))
            throw new ArgumentException($"A node type with id '{type.Id}' is already registered.", nameof(type));
    }

    /// <summary>Looks up a node type by id, throwing when unknown.</summary>
    public NodeType Get(string id)
        => _types.TryGetValue(id ?? throw new ArgumentNullException(nameof(id)), out var type)
            ? type
            : throw new UnknownNodeTypeException(id);

    public NodeType this[string id] => Get(id);

    public bool Contains(string id) => id is not null && _types.ContainsKey(id);

    public IEnumerable<NodeType> All => _types.Values;
}
