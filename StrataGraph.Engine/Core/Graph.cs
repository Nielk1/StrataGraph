namespace StrataGraph.Engine.Core;

/// <summary>Category used by the local registry and workflow pickers.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<WorkflowCategory>))]
public enum WorkflowCategory { General, Importer, Exporter, Tool, Derived }

public sealed class Graph
{
    public WorkflowCategory Category { get; set; }
    public string? Name { get; set; }
    /// <summary>Optional plain text shown above the workflow's inputs, even if it has no globals.</summary>
    public string? Instructions { get; set; }
    public List<GlobalVariable> Globals { get; } = new();
    public List<Node> Nodes { get; } = new();
    public List<Connection> Connections { get; } = new();

    /// <summary>Looks up a node by id, throwing when absent.</summary>
    public Node this[string id]
        => Nodes.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal))
           ?? throw new NodeNotFoundException(id);

    /// <summary>Adds a node, assigning it a unique id ("n1", "n2", ...) when it has none.</summary>
    public Node AddNode(Node node)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));
        if (node.Graph is not null && !ReferenceEquals(node.Graph, this))
            node.Graph.RemoveNode(node);
        if (string.IsNullOrEmpty(node.Id))
            node.Id = NextFreeId();
        if (Nodes.Any(n => string.Equals(n.Id, node.Id, StringComparison.Ordinal)))
            throw new DuplicateNodeIdException(node.Id);
        Nodes.Add(node);
        node.Graph = this;
        try { RefreshPins(node); }
        catch { Nodes.Remove(node); node.Graph = null; throw; }
        return node;
    }

    private string NextFreeId()
    {
        for (int i = 1; ; i++)
        {
            var id = "n" + i;
            if (!Nodes.Any(n => string.Equals(n.Id, id, StringComparison.Ordinal)))
                return id;
        }
    }

    /// <summary>Removes a node and any connections touching it.</summary>
    public void RemoveNode(Node node)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));
        foreach (var connection in Connections.Where(c => c.SourceNode == node || c.TargetNode == node).ToList())
        {
            RemoveConnectionInternal(connection);
            if (!ReferenceEquals(connection.TargetNode, node))
                InvalidateDownstream(connection.TargetNode);
        }
        Nodes.Remove(node);
        node.Graph = null;
        RefreshPins(node);
    }

    /// <summary>
    /// Adds a global variable to the graph's global list (wiring its owning-graph back-pointer so its
    /// name/type edits route through the graph). A null/whitespace <paramref name="name"/> is replaced
    /// with a unique auto-name ("global_1", "global_2", …) that avoids the names already in use.
    /// </summary>
    /// <exception cref="DuplicateGlobalNameException">A global with that (ordinal) name already exists.</exception>
    public GlobalVariable AddGlobal(GlobalVariable variable)
    {
        if (variable is null) throw new ArgumentNullException(nameof(variable));
        if (string.IsNullOrWhiteSpace(variable.Name))
            variable.Name = NextFreeGlobalName();
        if (Globals.Any(g => string.Equals(g.Name, variable.Name, StringComparison.Ordinal)))
            throw new DuplicateGlobalNameException(variable.Name);
        ApplyPins(variable);
        variable.Owner = this;
        Globals.Add(variable);
        return variable;
    }

    /// <summary>A unique "global_N" name that no current global uses.</summary>
    private string NextFreeGlobalName()
    {
        for (int i = 1; ; i++)
        {
            var name = "global_" + i;
            if (!Globals.Any(g => string.Equals(g.Name, name, StringComparison.Ordinal)))
                return name;
        }
    }

    /// <summary>
    /// Renames a global variable from <paramref name="oldName"/> to <paramref name="newName"/>, re-pointing
    /// every <see cref="GlobalReference"/> pin across every node that bound to it. This is the one
    /// atomic entry point for a rename: the engine resolves pins by an ordinal name comparison, so a
    /// rename that does not re-point the pins would leave them dangling (the global would read as
    /// missing at run time). Callers that rename through <see cref="GlobalVariable.Name"/> get this
    /// for free; call it directly when mutating the list yourself.
    /// </summary>
    /// <exception cref="DuplicateGlobalNameException">Another global already owns <paramref name="newName"/>.</exception>
    public void RenameGlobal(string oldName, string newName)
    {
        var next = newName ?? "";
        var variable = Globals.FirstOrDefault(g => string.Equals(g.Name, oldName, StringComparison.Ordinal))
            ?? throw new MissingGlobalVariableException(oldName, null);
        if (string.IsNullOrWhiteSpace(next))
            throw new ArgumentException("Global name must not be empty.", nameof(newName));
        if (!string.Equals(oldName, next, StringComparison.Ordinal)
            && Globals.Any(g => !ReferenceEquals(g, variable) && string.Equals(g.Name, next, StringComparison.Ordinal)))
            throw new DuplicateGlobalNameException(next);

        variable.NameStorage = next;
        RepaintPins(oldName, next);
    }
    /// <summary>Manual retyping is available only to unbound globals.</summary>
    public void ChangeGlobalType(GlobalVariable variable, Type newType)
    {
        if (variable is null) throw new ArgumentNullException(nameof(variable));
        if (newType is null) throw new ArgumentNullException(nameof(newType));
        if (!ReferenceEquals(Globals.FirstOrDefault(g => ReferenceEquals(g, variable)), variable))
            throw new MissingGlobalVariableException(variable.Name, null);
        if (Bindings(variable.Name).Any() && variable.DataType != newType)
            throw new InvalidOperationException($"Unpin '{variable.Name}' before changing its type.");
        if (variable.DataType != newType) variable.Retype(newType);
    }

    /// <summary>
    /// Re-points every <see cref="GlobalReference"/> pin on every node whose stored name matches
    /// <paramref name="oldName"/> (ordinal — the same comparison the engine uses to resolve pins) to
    /// <paramref name="newName"/>, and clears the run state of the affected nodes so their last
    /// results are not replayed from a stale cache.
    /// </summary>
    internal void RepaintPins(string oldName, string newName)
    {
        if (string.Equals(oldName, newName, StringComparison.Ordinal)) return;
        foreach (var node in Nodes)
        {
            var touched = false;
            foreach (var port in node.Inputs)
            {
                if (port is InputPort { Value: GlobalReference { Name: var pinName } reference }
                    && string.Equals(pinName, oldName, StringComparison.Ordinal))
                {
                    reference.Name = newName;
                    touched = true;
                }
            }
            if (touched) node.ClearState();
        }
    }

    private IEnumerable<PortSpec> Bindings(string name) =>
        from node in Nodes
        from slot in node.Type.Inputs
        where node.GetRawValue(slot.Name) is GlobalReference pin && pin.Name == name
            && slot.DataType != typeof(object) && ValueEditors.Supports(slot.DataType)
        select slot;

    private void RefreshPins(Node node)
    {
        foreach (var input in node.Inputs.OfType<InputPort>())
            if (input.Pin != null) RefreshGlobal(input.Pin.Name);
    }

    internal void RefreshGlobal(string name)
    {
        var global = Globals.FirstOrDefault(g => g.Name == name);
        if (global != null) ApplyPins(global);
    }

    // A plain text consumer can share a path. Two different concrete types or
    // contradictory specialized editors would make the result depend on pin order.
    internal (Type Type, IValueEditor Editor)? Binding(string name)
    {
        var slots = Bindings(name).ToArray();
        if (slots.Length == 0) return null;
        var type = slots[0].DataType;
        if (slots.Any(s => s.DataType != type))
            throw new InvalidWorkflowException($"Global '{name}' has incompatible input types. Use separate globals or a Cast node.");

        var fallback = ValueEditors.EditorFor(type);
        var editors = slots.Select(s => s.Editor ?? fallback)
            .Where(e => e.VariantId != fallback.VariantId).DistinctBy(e => e.VariantId).ToArray();
        if (editors.Length <= 1) return (type, editors.FirstOrDefault() ?? fallback);
        if (editors.All(e => e is FilePathEditor) &&
            editors.Cast<FilePathEditor>().Select(e => (e.IsSave, e.IsDirectory)).Distinct().Count() == 1)
            return (type, FilePathEditor.Merge(editors.Cast<FilePathEditor>()));
        throw new InvalidWorkflowException($"Global '{name}' has conflicting editors. Use separate globals.");
    }

    private void ApplyPins(GlobalVariable variable)
    {
        if (Binding(variable.Name) is not { } binding) return;
        if (variable.DataType != binding.Type) variable.Retype(binding.Type);
        variable.Editor = binding.Editor;
    }

    /// <summary>Input plug types, including array elements and generic arguments.</summary>
    public IReadOnlyList<Type> InputPlugTypes()
    {
        var types = new HashSet<Type>();
        foreach (var node in Nodes)
            foreach (var spec in node.Type.Inputs)
                NodeRegistration.FlattenTypes(types, spec.DataType);
        return types.OrderBy(t => t.FullName, StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Connects <paramref name="source"/> to <paramref name="target"/>.
    /// Rejects type mismatches and cycles; replaces any existing connection feeding the target.
    /// </summary>
    public Connection Connect(OutputPort source, InputPort target)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (target is null) throw new ArgumentNullException(nameof(target));
        if (!PortTypesCompatible(source, target))
            throw new TypeMismatchException(source, target);

        var from = source.Owner;
        var to = target.Owner;
        if (from == to)
            throw new CycleException(from, to);
        if (CanReach(to, from))
            throw new CycleException(from, to);

        if (target.Upstream is { } previous)
        {
            previous.Downstream = null;
            target.Upstream = null;
            Connections.RemoveAll(c => c.Source == previous && c.Target == target);
        }

        var connection = new Connection(source, target);
        source.Downstream = target;
        target.Upstream = source;
        Connections.Add(connection);
        InvalidateDownstream(to);
        return connection;
    }

    /// <summary>Removes the connection feeding <paramref name="target"/>, if any.</summary>
    public void Disconnect(InputPort target)
    {
        if (target?.Upstream is { } upstream)
        {
            upstream.Downstream = null;
            target.Upstream = null;
            Connections.RemoveAll(c => c.Source == upstream && c.Target == target);
            InvalidateDownstream(target.Owner);
        }
    }

    /// <summary>
    /// Clears the run status of <paramref name="start"/> and of every node downstream of it: a
    /// structural change (or a changed value) means those nodes' last results no longer reflect the
    /// current graph, so they must not keep showing a stale colour.
    /// </summary>
    internal void InvalidateDownstream(Node start)
    {
        if (start is null) return;
        var seen = new HashSet<Node>();
        var queue = new Queue<Node>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!seen.Add(current)) continue;
            current.ClearState();
            foreach (var port in current.Outputs)
            {
                var next = (port as OutputPort)?.Downstream?.Owner;
                if (next is not null) queue.Enqueue(next);
            }
        }
    }

    private void RemoveConnectionInternal(Connection connection)
    {
        connection.Source.Downstream = null;
        connection.Target.Upstream = null;
        Connections.Remove(connection);
    }

    /// <summary>Whether <paramref name="to"/> is reachable from <paramref name="from"/> following data flow.</summary>
    internal static bool CanReach(Node from, Node to)
    {
        var seen = new HashSet<Node>();
        var queue = new Queue<Node>();
        queue.Enqueue(from);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!seen.Add(current)) continue;
            foreach (var port in current.Outputs)
            {
                var next = (port as OutputPort)?.Downstream?.Owner;
                if (next is null) continue;
                if (ReferenceEquals(next, to)) return true;
                if (seen.Add(next)) queue.Enqueue(next);
            }
        }
        return false;
    }

    /// <summary>
    /// Whether a value produced by <paramref name="source"/> can feed <paramref name="target"/>:
    /// identical types, or one side is Any (the concrete type is then checked when the value is
    /// consumed, at evaluation time). A scalar element type also matches an array of that element
    /// (and vice versa): a "To X" cast declares X but yields an X array when it is given one. An
    /// interface-typed input accepts any output whose concrete type implements that interface
    /// (polymorphic input — the value is checked against the interface when it is consumed).
    /// </summary>
    internal static bool PortTypesCompatible(Port source, Port target)
    {
        if (source.IsAny || target.IsAny)
            return true;
        // A rank-agnostic plug (T[*]) flows with the same element at any rank — a T, T[], T[,], or another T[*] —
        // so one node serves every dimension. A concrete T[] into a T[,] has no such magic: it falls through
        // below and is rejected (the element alone never implies a rank change for a concrete plug).
        if (Types.AnyRank.IsAnyRankType(source.DataType) || Types.AnyRank.IsAnyRankType(target.DataType))
        {
            var anySource = Types.AnyRank.LeafElement(source.DataType);
            var anyTarget = Types.AnyRank.LeafElement(target.DataType);
            return anySource is not null && anySource == anyTarget;
        }
        if (source.DataType == target.DataType)
            return true;
        if (source.DataType == target.DataType.GetElementType()
            || target.DataType == source.DataType.GetElementType())
            return true;
        // A plug field is interchangeable with its native array: same dimensionality and an element
        // that matches (or an interface element the concrete element implements — polymorphic input).
        if (Types.PlugField.TryShape(source.DataType, out int sourceDim, out Type? sourceElement)
            && Types.PlugField.TryShape(target.DataType, out int targetDim, out Type? targetElement)
            && sourceDim == targetDim && sourceElement is not null && targetElement is not null
            && (sourceElement == targetElement || (targetElement.IsInterface && targetElement.IsAssignableFrom(sourceElement))))
            return true;
        return target.DataType.IsInterface && target.DataType.IsAssignableFrom(source.DataType);
    }

    /// <summary>Validates the whole graph (connection types and acyclicity), throwing on the first problem.</summary>
    public void Validate()
    {
        foreach (var connection in Connections)
            if (!PortTypesCompatible(connection.Source, connection.Target))
                throw new TypeMismatchException(connection.Source, connection.Target);
        foreach (var node in Nodes)
            if (CanReach(node, node))
                throw new CycleException(node, node);
    }

    /// <summary>
    /// Deep-copies this graph: a new graph with the same name and globals, a fresh copy of each node
    /// (its type, layout and configured input slots), and the same connections re-wired between the
    /// copies. Node ids are preserved so the connections can be re-linked. This is what lets a workflow
    /// be instantiated many times (as a sub-workflow, or re-run by a runner) without the instances
    /// sharing mutable node state.
    /// </summary>
    public Graph Clone()
    {
        var clone = new Graph { Name = Name, Category = Category, Instructions = Instructions };
        foreach (var global in Globals)
            clone.AddGlobal(new GlobalVariable
            {
                Name = global.Name,
                Description = global.Description,
                DataType = global.DataType,
                Value = global.Value,
                Editor = global.Editor,
            });
        foreach (var node in Nodes)
        {
            var nodeClone = node.Clone();
            nodeClone.Id = node.Id; // preserve ids so connections below can re-link by node id
            clone.AddNode(nodeClone);
        }
        foreach (var connection in Connections)
        {
            var source = clone[connection.SourceNode.Id].Outputs.OfType<OutputPort>().FirstOrDefault(p => p.Name == connection.Source.Name);
            var target = clone[connection.TargetNode.Id].Inputs.OfType<InputPort>().FirstOrDefault(p => p.Name == connection.Target.Name);
            if (source is not null && target is not null)
                clone.Connect(source, target);
        }
        return clone;
    }
}
