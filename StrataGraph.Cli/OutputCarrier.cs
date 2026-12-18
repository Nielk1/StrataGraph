using System.Text.Json;
using System.Text.Json.Nodes;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Types;

namespace StrataGraph.Cli;

/// <summary>
/// Builds the JSON carrier written to the CLI's standard output: one JSON object whose members are the
/// workflow's named outputs. Each output value is classified by its runtime type and rendered accordingly:
/// <list type="bullet">
///   <item>a <b>simple</b> value (null, bool, number, string, enum, or a small 1-D array of those) is emitted
///         inline, as JSON;</item>
///   <item>a <b>complex</b> value (an <see cref="ISavable"/>, a <see cref="StreamValue"/>, an
///         <see cref="ImageMap8"/>, or any other engine payload such as a plug field) is emitted as a
///         reference descriptor that tells the consumer what it is and how to reach it — a byte count, a
///         conventional extension, a type name — so a consumer that does not need it can simply skip over it.</item>
/// </list>
/// The carrier is deliberately self-describing: extra data (byte counts, extensions, type names) is cheap to
/// include and lets a downstream tool route a value without re-running the graph.
/// </summary>
public static class OutputCarrier
{
    /// <summary>The maximum number of 1-D array elements rendered inline before the value becomes a reference descriptor.</summary>
    private const int InlineArrayLimit = 64;

    /// <summary>
    /// Builds the carrier object for the given named outputs. When <paramref name="requested"/> is non-empty,
    /// only those named outputs are included (case-insensitive); otherwise every output is included.
    /// </summary>
    public static JsonObject Build(IReadOnlyDictionary<string, object?> outputs, IReadOnlySet<string>? requested)
    {
        var carrier = new JsonObject();
        foreach (var (name, value) in outputs)
        {
            if (requested is { Count: > 0 } && !requested.Contains(name))
                continue;
            carrier[name] = RenderValue(value);
        }
        return carrier;
    }

    /// <summary>
    /// Renders a single output value as a JSON node: a reference descriptor for a complex payload, an inline
    /// JSON value for a simple one. This is the type-driven routing the carrier is built on.
    /// </summary>
    public static JsonNode? RenderValue(object? value) => value switch
    {
        null => null,
        ISavable savable => RenderSavable(savable),
        StreamValue stream => RenderStream(stream),
        ImageMap8 image => RenderImage(image),
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        Enum e => JsonValue.Create(e.ToString()),
        _ => RenderSimpleOrReference(value),
    };

    private static JsonObject RenderSavable(ISavable savable)
    {
        var bytes = savable.ToBytes();
        var node = new JsonObject { ["$type"] = "savable", ["$bytes"] = bytes.LongLength };
        if (!string.IsNullOrEmpty(savable.SuggestedExtension))
            node["$ext"] = savable.SuggestedExtension;
        return node;
    }

    private static JsonObject RenderStream(StreamValue stream)
    {
        var node = new JsonObject
        {
            ["$type"] = "stream",
            ["$canRead"] = stream.Stream.CanRead,
            ["$canSeek"] = stream.Stream.CanSeek,
        };
        try { if (stream.Stream.CanSeek) node["$length"] = stream.Stream.Length; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { /* omit $length */ }
        return node;
    }

    private static JsonObject RenderImage(ImageMap8 image) => new()
    {
        ["$type"] = "image",
        ["$width"] = image.W,
        ["$height"] = image.H,
        ["$format"] = image.Format,
        ["$bytes"] = (long)image.Pixels.LongLength,
    };

    private static JsonNode? RenderSimpleOrReference(object value)
    {
        var type = value.GetType();

        // Scalars and enums render inline via their JSON-serialisable form.
        if (type.IsPrimitive || type.IsEnum || value is decimal or DateTime or DateTimeOffset or TimeSpan or Guid)
            return ToJsonNode(value);

        // A small 1-D array of simple values renders as a JSON array; anything else (a 2-D/multidimensional
        // array, a plug field, a large array, an unknown payload) becomes a reference descriptor.
        if (value is Array { Rank: 1 } array && array.Length <= InlineArrayLimit && AllSimple(array))
        {
            var json = new JsonArray();
            foreach (var element in array)
                json.Add(RenderValue(element));
            return json;
        }

        return new JsonObject
        {
            ["$type"] = "payload",
            ["$runtimeType"] = TypeDisplay.Name(type),
        };
    }

    private static bool AllSimple(Array array)
    {
        foreach (var element in array)
        {
            if (element is null) continue;
            var t = element.GetType();
            if (t.IsPrimitive || t.IsEnum || element is decimal or string) continue;
            return false;
        }
        return true;
    }

    private static JsonNode? ToJsonNode(object value)
    {
        try { return JsonSerializer.SerializeToNode(value); }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException)
        {
            return new JsonObject { ["$type"] = "payload", ["$runtimeType"] = TypeDisplay.Name(value.GetType()) };
        }
    }
}