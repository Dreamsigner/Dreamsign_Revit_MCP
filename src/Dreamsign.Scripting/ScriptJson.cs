using System.Collections;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Dreamsign.Scripting;

/// <summary>
/// Converts script values to JSON with bounded depth and size. Autodesk objects, cycles, values past
/// the depth limit and values that fail to serialize become their text; Autodesk objects are never reflected.
/// </summary>
internal static class ScriptJson
{
    internal const int MaxDepth = 8;
    private const int MaxItems = 10000;
    private static readonly JsonSerializerOptions[] OptionsByRemainingDepth = Enumerable.Range(0, MaxDepth + 1).Select(depth => new JsonSerializerOptions
    {
        MaxDepth = Math.Max(1, depth),
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        Converters = { new AutodeskAsTextConverterFactory() }
    }).ToArray();

    public static JsonNode? ToNode(object? value) => ToNode(value, 0, new HashSet<object>(ReferenceEqualityComparer.Instance));

    private static JsonNode? ToNode(object? value, int depth, HashSet<object> ancestors)
    {
        switch (value)
        {
            case null:
                return null;
            case JsonNode node:
                return node.DeepClone();
            case string or char or bool or byte or sbyte or short or ushort or int or uint or long or ulong or decimal:
                return JsonValue.Create(JsonSerializer.SerializeToElement(value));
            case double d:
                return double.IsFinite(d) ? JsonValue.Create(d) : JsonValue.Create(d.ToString(CultureInfo.InvariantCulture));
            case float f:
                return float.IsFinite(f) ? JsonValue.Create(f) : JsonValue.Create(f.ToString(CultureInfo.InvariantCulture));
        }
        var type = value.GetType();
        if (IsAutodesk(type) || depth >= MaxDepth)
            return Text(value);
        var tracked = !type.IsValueType;
        if (tracked && !ancestors.Add(value))
            return Text(value);
        try
        {
            return value switch
            {
                IDictionary dictionary => Dictionary(dictionary, depth, ancestors),
                IEnumerable items => new JsonArray(items.Cast<object?>().Take(MaxItems).Select(item => ToNode(item, depth + 1, ancestors)).ToArray()),
                _ => JsonSerializer.SerializeToNode(value, type, OptionsByRemainingDepth[MaxDepth - depth])
            };
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException or ScriptTimeoutException))
        {
            // An enumerator or property getter of a script object may throw anything; its text is the documented fallback.
            return Text(value);
        }
        finally
        {
            if (tracked)
                ancestors.Remove(value);
        }
    }

    private static JsonObject Dictionary(IDictionary dictionary, int depth, HashSet<object> ancestors)
    {
        var result = new JsonObject();
        foreach (DictionaryEntry entry in dictionary)
        {
            if (result.Count >= MaxItems)
                break;
            var key = entry.Key?.ToString() ?? "";
            if (!result.ContainsKey(key))
                result[key] = ToNode(entry.Value, depth + 1, ancestors);
        }
        return result;
    }

    internal static bool IsAutodesk(Type type)
        => type.Namespace is { } ns && (ns == "Autodesk" || ns.StartsWith("Autodesk.", StringComparison.Ordinal));

    private static JsonValue Text(object value) => JsonValue.Create(SafeText(value));

    private static string SafeText(object? value)
    {
        try
        {
            return value?.ToString() ?? "";
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException or ScriptTimeoutException))
        {
            return value!.GetType().FullName ?? "object";
        }
    }

    /// <summary>Writes any Autodesk object nested in a serialized value as its text, without reflecting it.</summary>
    private sealed class AutodeskAsTextConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => IsAutodesk(typeToConvert);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
            => (JsonConverter)Activator.CreateInstance(typeof(TextConverter<>).MakeGenericType(typeToConvert))!;
    }

    private sealed class TextConverter<T> : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException("Autodesk objects are written as text only");

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            => writer.WriteStringValue(SafeText(value));
    }
}
