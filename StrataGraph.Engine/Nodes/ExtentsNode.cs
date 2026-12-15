using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Minimum and maximum of a value of comparable elements, at <b>any</b> rank: a scalar, an array, or a
/// plug field. The ports are <c>T[*]</c> (rank-agnostic), so this ONE node per element type serves every
/// dimension instead of a separate node per array rank. (Port of the old ExtentsValueNode, generalized.)
/// </summary>
public sealed class ExtentsNode<O> : Node where O : IComparable
{
    internal ExtentsNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();

        // A null (or absent) input is "no data", not an error: emit null min/max so the null
        // propagates downstream (e.g. a Coalesce node picks the branch that has data) instead of
        // aborting the whole run. This is what makes "height16 or height32, whichever the TER file
        // carries" pipelines work.
        if (!ctx.TryGetInput<object>("value", out var input) || input is null)
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["min"] = null, ["max"] = null });

        // A rank-agnostic read: min/max over every element, at whatever rank the value carries
        // (a scalar, a T[], a T[,], a 0D/1D/2D field, …) — one code path for all of them.
        O min = default!, max = default!;
        bool have = false;
        var shape = Types.PlugField.ShapeOf(input);
        if (shape.Length == 0)
        {
            var scalar = ToComparable(Types.PlugField.ScalarOf(input)!);
            min = max = scalar;
            have = true;
        }
        else
        {
            var index = new int[shape.Length];
            long total = 1;
            foreach (var len in shape) total *= len;
            for (long n = 0; n < total; n++)
            {
                var value = ToComparable(Types.PlugField.IndexAt(input, index)!);
                if (!have || value.CompareTo(min) < 0) { min = value; have = true; }
                if (!have || value.CompareTo(max) > 0) max = value;
                for (int d = shape.Length - 1; d >= 0; d--) { if (++index[d] < shape[d]) break; index[d] = 0; }
            }
        }

        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["min"] = have ? min : null, ["max"] = have ? max : null });
    }

    /// <summary>Casts a value's element to the comparable element type (identity when it already is one).</summary>
    private static O ToComparable(object value)
        => value is O o ? o : (O)Convert.ChangeType(value, typeof(O), System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>The type of an <see cref="ExtentsNode{O}"/> for comparable <typeparamref name="O"/> elements at any rank.</summary>
public sealed class ExtentsNodeType<O> : NodeType where O : IComparable
{
    public ExtentsNodeType(string id) : base(id) { }

    public override string Name => $"Extents ({TypeDisplay.Name(typeof(O))})";
    public override string? Description => "Minimum and maximum of a value of comparable elements, at any rank (scalar, array, or field).";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        // T[*]: the input rank is whatever the value carries — a T, a T[], a T[,], a field, …
        PortSpec.AnyRank("value", typeof(O), "A scalar, array, or field of comparable values (any rank)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        // min/max are single values (the extremes), so they stay concrete T, not T[*].
        new PortSpec("min", typeof(O)),
        new PortSpec("max", typeof(O)),
    };

    public override Node Create() => new ExtentsNode<O>(this);
}

/// <summary>Creates <see cref="ExtentsNodeType{O}"/> variants for element types at run time.</summary>
public static class ExtentsNodeTypes
{
    /// <summary>Creates the Extents node type for a comparable element type, keeping the established id scheme ("extents." + short name).</summary>
    public static NodeType For(Type element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        if (element == typeof(Int8)) return new ExtentsNodeType<Int8>("extents.int8");
        if (element == typeof(Int16)) return new ExtentsNodeType<Int16>("extents.int16");
        if (element == typeof(Int32)) return new ExtentsNodeType<Int32>("extents.int32");
        if (element == typeof(UInt8)) return new ExtentsNodeType<UInt8>("extents.uint8");
        if (element == typeof(UInt32)) return new ExtentsNodeType<UInt32>("extents.uint32");
        if (element == typeof(UInt4)) return new ExtentsNodeType<UInt4>("extents.uint4");
        if (element == typeof(float)) return new ExtentsNodeType<float>("extents.float32");
        if (element == typeof(double)) return new ExtentsNodeType<double>("extents.float64");
        throw new ArgumentException($"No Extents node for element type '{element.Name}'.", nameof(element));
    }
}

/// <summary>
/// The node-registration factory for Extents nodes: one is emitted for every in-use element type the
/// engine can take min/max of (see <see cref="NodeRegistrationAttribute"/>).
/// </summary>
public static class ExtentsNodeRegistration
{
    /// <summary>Whether an Extents node can be built for this element type.</summary>
    public static bool Supports(Type element) => element is not null && (
        element == typeof(Int8) || element == typeof(Int16) || element == typeof(Int32)
        || element == typeof(UInt8) || element == typeof(UInt32) || element == typeof(UInt4)
        || element == typeof(float) || element == typeof(double));

    [NodeRegistration]
    public static IEnumerable<NodeType> Register(ISet<string> existingIds, Type[] inputTypes, Type[] outputTypes)
    {
        foreach (var element in inputTypes.Concat(outputTypes).Distinct())
        {
            if (!Supports(element)) continue;
            var nodeType = ExtentsNodeTypes.For(element);
            if (existingIds.Contains(nodeType.Id)) continue;
            yield return nodeType;
        }
    }
}
