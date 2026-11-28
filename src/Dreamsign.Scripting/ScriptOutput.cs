using System.Text.Json.Nodes;

namespace Dreamsign.Scripting;

/// <summary>Collects what a script prints, as JSON values, without ever exceeding a character cap.</summary>
public sealed class ScriptOutput
{
    public ScriptOutput(int maxChars)
    {
        if (maxChars < 2)
            throw new ArgumentOutOfRangeException(nameof(maxChars));
        MaxChars = maxChars;
    }

    public int MaxChars
    {
        get;
    }
    public JsonArray Lines { get; } = [];
    public bool Truncated
    {
        get; private set;
    }

    /// <summary>Length of <see cref="Lines"/> serialized as a compact JSON array.</summary>
    public int Length { get; private set; } = 2;

    public void Text(string text) => Append(JsonValue.Create(text ?? ""));

    public void Row(params object?[] values) => Append(new JsonArray((values ?? []).Select(ToNode).ToArray()));

    public void Table(IEnumerable<object?[]> rows, params string[] headers)
    {
        var table = new JsonArray();
        foreach (var row in rows ?? [])
            table.Add(new JsonArray((row ?? []).Select(ToNode).ToArray()));
        Append(new JsonObject
        {
            ["columns"] = new JsonArray((headers ?? []).Select(h => (JsonNode?)JsonValue.Create(h)).ToArray()),
            ["rows"] = table
        });
    }

    public void Count(string label, int n) => Append(new JsonObject { [label ?? ""] = n });

    /// <summary>Adds one value unless it would exceed the cap; after the first drop, every later value is dropped.</summary>
    private void Append(JsonNode? value)
    {
        if (Truncated)
            return;
        var size = (value?.ToJsonString().Length ?? 4) + (Lines.Count > 0 ? 1 : 0);
        if (Length + size > MaxChars)
        {
            Truncated = true;
            return;
        }
        Lines.Add(value);
        Length += size;
    }

    internal void MarkTruncated() => Truncated = true;

    /// <summary>Converts a script value to JSON. Revit objects, cycles, values nested deeper than 8 levels and unserializable values become their text.</summary>
    public static JsonNode? ToNode(object? value) => ScriptJson.ToNode(value);
}
