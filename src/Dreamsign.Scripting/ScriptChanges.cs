using System.Text.Json.Nodes;

namespace Dreamsign.Scripting;

/// <summary>Accumulates element changes across the transactions of one script run.</summary>
public sealed class ScriptChanges
{
    private const int SampleSize = 20;
    private readonly HashSet<long> created = [];
    private readonly HashSet<long> modified = [];
    private readonly HashSet<long> deleted = [];
    private readonly List<string> inputs = [];

    public int Created => created.Count;
    public int Modified => modified.Count;
    public int Deleted => deleted.Count;
    public bool HasChanges => Created > 0 || Modified > 0 || Deleted > 0;
    public bool HasInputs => inputs.Count > 0;

    public void Record(IEnumerable<long> added, IEnumerable<long> changed, IEnumerable<long> removed)
    {
        foreach (var id in added)
        {
            if (deleted.Remove(id))
                modified.Add(id);
            else
                created.Add(id);
        }

        foreach (var id in changed)
            if (!created.Contains(id) && !deleted.Contains(id))
                modified.Add(id);

        foreach (var id in removed)
        {
            modified.Remove(id);
            if (!created.Remove(id))
                deleted.Add(id);
        }
    }

    /// <summary>Records the fingerprint of a file used by a trusted script helper.</summary>
    public void RecordInput(string fingerprint) => inputs.Add(fingerprint);

    /// <summary>New elements can receive different IDs when the script is run again.</summary>
    public bool Matches(ScriptChanges other) => Created == other.Created
        && modified.SetEquals(other.modified) && deleted.SetEquals(other.deleted)
        && inputs.SequenceEqual(other.inputs, StringComparer.Ordinal);

    public JsonObject Summary() => new()
    {
        ["created"] = Created,
        ["modified"] = Modified,
        ["deleted"] = Deleted,
        ["created_ids"] = Sample(created),
        ["modified_ids"] = Sample(modified),
        ["deleted_ids"] = Sample(deleted)
    };

    internal ScriptChanges Copy()
    {
        var copy = new ScriptChanges();
        copy.created.UnionWith(created);
        copy.modified.UnionWith(modified);
        copy.deleted.UnionWith(deleted);
        copy.inputs.AddRange(inputs);
        return copy;
    }

    private static JsonArray Sample(IEnumerable<long> ids) => new(ids.Order().Take(SampleSize)
        .Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
}
