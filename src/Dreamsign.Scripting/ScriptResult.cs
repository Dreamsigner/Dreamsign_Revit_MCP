using System.Text.Json.Nodes;

namespace Dreamsign.Scripting;

/// <summary>Builds the JSON envelopes returned for a script run.</summary>
public static class ScriptResult
{
    private const int MaxMessageChars = 400;
    private const int MaxDiagnostics = 20;
    private const int MaxDocuments = 20;

    /// <summary>Success envelope. The return value counts toward the output cap; when it does not fit it is dropped and the result is marked truncated.</summary>
    public static JsonObject Success(ScriptOutput output, object? returnValue, long elapsedMs)
    {
        ArgumentNullException.ThrowIfNull(output);
        var value = ScriptOutput.ToNode(returnValue);
        if (value is not null && output.Length + value.ToJsonString().Length > output.MaxChars)
        {
            value = null;
            output.MarkTruncated();
        }
        return new JsonObject
        {
            ["success"] = true,
            ["output"] = output.Lines.DeepClone(),
            ["truncated"] = output.Truncated,
            ["return"] = value,
            ["elapsed_ms"] = elapsedMs
        };
    }

    /// <summary>
    /// Adds the per-document outcome of an apply: <c>documents</c> (at most 20, with <c>documents_total</c> when capped),
    /// and <c>outcome_unknown</c> when a status is "unknown".
    /// </summary>
    public static void AddDocumentStatuses(JsonObject result, IReadOnlyList<(string Document, string Path, string Status)> statuses)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(statuses);
        result["documents"] = new JsonArray(statuses.Take(MaxDocuments)
            .Select(s => (JsonNode?)new JsonObject { ["document"] = s.Document, ["path"] = s.Path, ["status"] = s.Status }).ToArray());
        if (statuses.Count > MaxDocuments)
            result["documents_total"] = statuses.Count;
        if (statuses.Any(s => s.Status == "unknown"))
            result["outcome_unknown"] = true;
    }

    public static JsonObject Failure(string code, string message, IReadOnlyList<string>? diagnostics = null)
    {
        var text = message ?? "";
        var result = new JsonObject
        {
            ["success"] = false,
            ["code"] = code,
            ["message"] = text.Length > MaxMessageChars ? text[..MaxMessageChars] : text
        };
        if (diagnostics is not null)
            result["diagnostics"] = new JsonArray(diagnostics.Take(MaxDiagnostics).Select(d => (JsonNode?)JsonValue.Create(d)).ToArray());
        return result;
    }
}
