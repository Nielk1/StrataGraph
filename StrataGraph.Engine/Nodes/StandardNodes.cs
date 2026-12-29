using System.Reflection;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// The built-in node set. Singleton node types are found by reflection (<c>[NodeExport]</c>,
/// see <see cref="NodeDiscovery"/>); the parameterized families (Value, Extents, Rasterize, Cast)
/// are emitted by <c>[NodeRegistration]</c> factories for the data types those nodes use, driven to a
/// fixed point (see <see cref="NodeRegistration"/>). Adding a node — or a new data type it uses —
/// never requires touching this class.
/// </summary>
public static class StandardNodes
{
    /// <summary>
    /// The short id segment for a rasterizable element type (the "X" in "rasterize.X" — e.g.
    /// <c>float</c> → "float32"); null for anything that has no rasterizer.
    /// </summary>
    public static string? RasterizeShortName(Type element)
        => ScalarTypes.IsNumber(element) ? TypeDisplay.Id(element) : null;

    /// <summary>
    /// Creates the built-in registry: every <c>[NodeExport]</c> node type in the engine assembly,
    /// plus every node type the <c>[NodeRegistration]</c> factories emit for the types those nodes
    /// use (see <see cref="NodeRegistration"/>). Extra assemblies (e.g. plugin DLLs) may be passed to
    /// register their node types alongside the built-ins.
    /// </summary>
    public static NodeRegistry Create(params Assembly[] additionalAssemblies)
    {
        // Built-ins first: on id clashes the engine's type wins.
        var assemblies = new[] { typeof(StandardNodes).Assembly }
            .Concat(additionalAssemblies ?? Array.Empty<Assembly>())
            .Where(a => a is not null)
            .Distinct()
            .ToArray();
        return NodeRegistration.Build(assemblies);
    }
}
