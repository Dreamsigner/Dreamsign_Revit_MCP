using System.Text.Json.Nodes;

namespace Dreamsign.Scripting;

/// <summary>Element changes of one script run, one <see cref="ScriptChanges"/> per document keyed by its session token.</summary>
public sealed class ScriptChangeSet
{
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);

    /// <summary>The changes of the document <paramref name="key"/>; the title, path and active flag of the first call are kept for the report.</summary>
    public ScriptChanges For(string key, string title, string path, bool active)
    {
        if (!entries.TryGetValue(key, out var entry))
        {
            entry = new Entry(title, path, active, new ScriptChanges());
            entries.Add(key, entry);
        }
        return entry.Changes;
    }

    /// <summary>Keys of the documents with net element changes or recorded inputs, in ordinal order.</summary>
    public IReadOnlyList<string> Touched => entries.Where(e => IsTouched(e.Value)).Select(e => e.Key).Order(StringComparer.Ordinal).ToArray();

    public bool Touches(string key) => entries.TryGetValue(key, out var entry) && IsTouched(entry);

    /// <summary>Same touched documents, and in each the same effects by <see cref="ScriptChanges.Matches"/>.</summary>
    public bool Matches(ScriptChangeSet other)
    {
        var touched = Touched;
        return touched.SequenceEqual(other.Touched, StringComparer.Ordinal)
            && touched.All(key => entries[key].Changes.Matches(other.entries[key].Changes));
    }

    /// <summary>One object per touched document, the active one first, then by title.</summary>
    public JsonArray Summary() => new(entries.Values.Where(IsTouched)
        .OrderByDescending(e => e.Active).ThenBy(e => e.Title, StringComparer.Ordinal)
        .Select(e => (JsonNode?)Describe(e)).ToArray());

    internal ScriptChangeSet Copy()
    {
        var copy = new ScriptChangeSet();
        foreach (var (key, entry) in entries)
            copy.entries.Add(key, entry with
            {
                Changes = entry.Changes.Copy()
            });
        return copy;
    }

    private static bool IsTouched(Entry entry) => entry.Changes.HasChanges || entry.Changes.HasInputs;

    private static JsonObject Describe(Entry entry)
    {
        var result = new JsonObject { ["document"] = entry.Title, ["path"] = entry.Path, ["active"] = entry.Active };
        foreach (var (name, value) in entry.Changes.Summary())
            result[name] = value?.DeepClone();
        return result;
    }

    private sealed record Entry(string Title, string Path, bool Active, ScriptChanges Changes);
}
