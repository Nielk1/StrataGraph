using System.Globalization;
using System.Text.Json.Serialization;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Types;

namespace StrataGraph.Documents;

/// <summary>Rank-zero outputs retain their type and round-trip text independently of any grid.</summary>
public sealed record Scalar(string Name,string Type,string Text,string Folder = "Values",string Semantic = "",string Binding = "")
{
    public static Scalar From(string name,object value)
    {
        var item = PlugField.ScalarOf(value) ?? throw new InvalidDataException($"Missing value for {name}.");
        if (item is not (IConvertible or Guid)) throw new NotSupportedException($"Unsupported scalar {name} ({item.GetType().Name}).");
        return new(name,TypeDisplay.Name(item.GetType()),Convert.ToString(item,CultureInfo.InvariantCulture)!);
    }
    public override string ToString() => $"{Name}  ·  {Text}";
}

public sealed record DocumentRun(Guid Id, string Title, Scalar[] Scalars, bool HasTemplate = false)
{
    [JsonIgnore] internal byte[]? Template { get; set; }
    public override string ToString() => Title;
    public string? Value(string key) =>
        Scalars.FirstOrDefault(s => s.Binding.Length>0 && string.Equals(s.Binding,key,StringComparison.OrdinalIgnoreCase))?.Text ??
        Scalars.FirstOrDefault(s => string.Equals(s.Name,key,StringComparison.OrdinalIgnoreCase))?.Text;
}
