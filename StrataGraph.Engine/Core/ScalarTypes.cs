using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;

namespace StrataGraph.Engine.Core;

/// <summary>Capabilities shared by the numeric node families. Discover once per closed
/// type. INumber supplies arithmetic and parsing, IConvertible supplies the scalar bridge.</summary>
public static class ScalarTypes
{
    private static readonly ConcurrentDictionary<Type, bool> Numbers = new();

    public static bool IsNumber(Type? type) => type != null && Numbers.GetOrAdd(type, static t =>
        t.IsValueType && t != typeof(char) && typeof(IConvertible).IsAssignableFrom(t)
        && Implements(t, typeof(INumber<>)));

    public static bool Implements(Type type, Type contract) => type.GetInterfaces().Any(i =>
        i.IsGenericType && i.GetGenericTypeDefinition() == contract && i.GenericTypeArguments[0] == type);

    // Standard scalar names can occur even in a graph with no nodes. Additional types
    // are supplied by the host's registry, never by searching unrelated loaded assemblies.
    internal static readonly Type[] BuiltIns = typeof(object).Assembly.ExportedTypes
        .Where(t => t.Namespace == "System" && (t.IsPrimitive || t == typeof(decimal)
            || t == typeof(string) || t == typeof(object)) && ValueEditors.Supports(t))
        .OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();

    internal static NodeType Create(Type family, string prefix, Type element)
    {
        if (!IsNumber(element)) throw new ArgumentException($"Unsupported numeric type '{element}'.", nameof(element));
        return (NodeType)Activator.CreateInstance(family.MakeGenericType(element), prefix + TypeDisplay.Id(element))!;
    }

    private static readonly ConcurrentDictionary<(Type Source, Type Target), Func<IConvertible, object>> Converters = new();

    internal static object ConvertNumber(IConvertible value, Type target)
    {
        // Keep the BCL's conversion/rounding rules for its built-in targets.
        if (Type.GetTypeCode(target) != TypeCode.Object)
            return Convert.ChangeType(value, target, CultureInfo.InvariantCulture)!;

        // Close generic math once per pair. Do not format every pixel as text when
        // converting a large numeric field to an extension type.
        return Converters.GetOrAdd((value.GetType(), target), static pair =>
        {
            var numeric = IsNumber(pair.Source);
            var method = typeof(ScalarTypes).GetMethod(numeric ? nameof(ConvertChecked) : nameof(Parse),
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            return method.MakeGenericMethod(numeric ? [pair.Source, pair.Target] : [pair.Target])
                .CreateDelegate<Func<IConvertible, object>>();
        })(value);
    }

    private static object ConvertChecked<TFrom, TTo>(IConvertible value)
        where TFrom : struct, INumber<TFrom> where TTo : struct, INumber<TTo> =>
        TTo.CreateChecked((TFrom)value);

    private static object Parse<T>(IConvertible value) where T : struct, INumber<T> =>
        T.Parse(value.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
}
