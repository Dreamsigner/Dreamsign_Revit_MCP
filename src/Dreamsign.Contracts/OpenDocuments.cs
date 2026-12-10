using System.Text.Json.Nodes;

namespace Dreamsign.Contracts;

/// <summary>An open document of the Revit session, as reported by <c>status</c>.</summary>
public sealed record OpenDocument(string Title, string Path, bool Active, bool IsFamily);

/// <summary>Lookup and reporting rules for the documents of a Revit session, shared by the add-in and the tests.</summary>
public static class OpenDocuments
{
    /// <summary>Most documents listed by <c>status</c>.</summary>
    public const int Max = 50;
    private const int MaxListedInErrors = 20;
    private static readonly string[] OpenableExtensions = [".rvt", ".rfa"];

    /// <summary>The only document whose title is exactly <paramref name="title"/>; throws <see cref="InvalidOperationException"/> when none or several match.</summary>
    public static T ByTitle<T>(IEnumerable<T> documents, Func<T, string> titleOf, Func<T, string> pathOf, string title)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var all = documents.ToList();
        var matches = all.Where(d => string.Equals(titleOf(d), title, StringComparison.Ordinal)).ToList();
        if (matches.Count == 1)
            return matches[0];
        if (matches.Count == 0)
            throw new InvalidOperationException($"No open document titled '{title}'. Open documents: " + List(all.Select(titleOf)));
        throw new InvalidOperationException($"{matches.Count} open documents are titled '{title}': " + List(matches.Select(pathOf)) + ". Select one from Docs by PathName");
    }

    /// <summary>True when both paths are absolute and name the same file, ignoring case.</summary>
    public static bool SamePath(string? left, string? right)
        => !string.IsNullOrEmpty(left) && !string.IsNullOrEmpty(right)
        && System.IO.Path.IsPathFullyQualified(left) && System.IO.Path.IsPathFullyQualified(right)
        && string.Equals(System.IO.Path.GetFullPath(left), System.IO.Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    /// <summary>The full path of an existing .rvt or .rfa file a script may open; throws for any other path.</summary>
    public static string ValidateOpenPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !System.IO.Path.IsPathFullyQualified(path))
            throw new ArgumentException("An absolute .rvt or .rfa path is required", nameof(path));
        if (!OpenableExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Only .rvt and .rfa files can be opened", nameof(path));
        var full = System.IO.Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new FileNotFoundException("File not found: " + full, full);
        return full;
    }

    /// <summary>Adds <c>documents</c> (at most <see cref="Max"/>) and <c>documents_truncated</c> to <paramref name="result"/>.</summary>
    public static void AddTo(JsonObject result, IEnumerable<OpenDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(result);
        var listed = documents.Take(Max + 1).ToList();
        result["documents"] = new JsonArray(listed.Take(Max).Select(d => (JsonNode)new JsonObject
        {
            ["title"] = d.Title,
            ["path"] = d.Path,
            ["active"] = d.Active,
            ["is_family"] = d.IsFamily
        }).ToArray());
        result["documents_truncated"] = listed.Count > Max;
    }

    private static string List(IEnumerable<string> values)
    {
        var all = values.ToList();
        var shown = string.Join(", ", all.Take(MaxListedInErrors));
        return all.Count > MaxListedInErrors ? shown + ", ..." : shown;
    }
}
