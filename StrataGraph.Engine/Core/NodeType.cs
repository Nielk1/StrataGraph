namespace StrataGraph.Engine.Core;

/// <summary>
/// The static description of a kind of node: its identity, ports and parameters.
/// Concrete node types declare their ports/parameters and create <see cref="Node"/> instances.
/// </summary>
public abstract class NodeType
{
    protected NodeType(string id)
    {
        Id = string.IsNullOrWhiteSpace(id) ? throw new ArgumentException("Node type id must not be empty.", nameof(id)) : id;
    }

    /// <summary>Stable identifier used in workflow files and the registry (e.g. "battlezone.ter.import").</summary>
    public string Id { get; }

    /// <summary>Display name shown in the editor.</summary>
    public abstract string Name { get; }

    /// <summary>
    /// The name shown in the node palette (defaults to the graph <see cref="Name"/>). A node type whose palette
    /// label should differ from its graph name (the rare case) overrides this.
    /// </summary>
    public virtual string PaletteName => Name;

    public virtual string? Description => null;

    /// <summary>
    /// The description shown in the node palette (defaults to the full <see cref="Description"/>). A node type whose
    /// palette label should be shorter and more concise than its full description (e.g. the "Bit Pack" nodes)
    /// overrides this so the palette does not bloat.
    /// </summary>
    public virtual string? PaletteDescription => Description;

    /// <summary>
    /// The palette group this node type appears under (e.g. "Values"). Defaults to the
    /// capitalized family segment of the id ("rasterize.rgb24.float32" -> "Rasterize"); node types whose
    /// display family differs from their id override it (e.g. "null.isnull" -> "Null Handling").
    /// </summary>
    public virtual string Group
    {
        get
        {
            var dot = Id.IndexOf('.', StringComparison.Ordinal);
            var family = dot > 0 ? Id[..dot] : "other";
            return family == "other" ? "Other" : char.ToUpperInvariant(family[0]) + family[1..];
        }
    }

    public virtual IReadOnlyList<PortSpec> Inputs { get; } = Array.Empty<PortSpec>();
    public virtual IReadOnlyList<PortSpec> Outputs { get; } = Array.Empty<PortSpec>();

    /// <summary>Creates a new, unconnected instance of this node.</summary>
    public abstract Node Create();
}
