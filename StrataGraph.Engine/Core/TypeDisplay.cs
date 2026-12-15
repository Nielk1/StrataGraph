namespace StrataGraph.Engine.Core;

/// <summary>
/// Consistent, human-friendly short names for data types (e.g. <c>float</c> → "Float32",
/// <c>Int16[,]</c> → "Int16[,]"). Used for node display names and port labels so a type reads the
/// same everywhere instead of leaking CLR names such as "Single".
/// </summary>
public static class TypeDisplay
{
    public static string Name(Type type)
    {
        if (type is null) return string.Empty;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Types.AnyRank<>))
            return Name(type.GetGenericArguments()[0]) + "[*]";
        if (type.IsArray)
        {
            var element = Name(type.GetElementType()!);
            return $"{element}[{new string(',', type.GetArrayRank() - 1)}]";
        }
        if (type.IsGenericType)
        {
            // A plug field is displayed as the native array it represents (IPlugField2D&lt;float&gt; → "Float32[,]").
            var fieldDim = Types.PlugField.FieldDim(type);
            if (fieldDim >= 0)
            {
                var fieldElement = Name(type.GetGenericArguments()[0]);
                return fieldDim == 0 ? fieldElement : $"{fieldElement}[{new string(',', fieldDim - 1)}]";
            }
            var rawName = type.Name.Split('`')[0];
            var arguments = string.Join(",", type.GetGenericArguments().Select(Name));
            return $"{rawName}<{arguments}>";
        }
        return type.Name switch
        {
            "Object" => "Any",
            "Single" => "Float32",
            "Double" => "Float64",
            "SByte" => "Int8",
            "Byte" => "UInt8",
            "Boolean" => "Bool",
            _ => type.Name,
        };
    }

    /// <summary>
    /// The friendly label for a <see cref="Types.IPlugField2D{T}"/> vector field: a 2D grid of
    /// <paramref name="components"/>-component vectors of <paramref name="element"/> (e.g. <c>Vector3D&lt;UInt8&gt;[&quot;,&quot;]</c>).
    /// A vector field's type already carries this (<c>IPlugField2D&lt;Vector3D&lt;byte&gt;&gt;</c> formats to the same
    /// label via <see cref="Name"/>), so this is a convenience for when the component count and element are
    /// known separately (e.g. the UI).
    /// </summary>
    public static string VectorName(int components, Type element)
        => $"Vector{components}D<{Name(element)}>[,]";
}