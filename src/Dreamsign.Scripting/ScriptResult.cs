using System.Text.Json.Nodes;

namespace Dreamsign.Scripting;

/// <summary>Builds the JSON envelopes returned for a script run.</summary>
public static class ScriptResult
{
    private const int MaxMessageChars = 400;
    private const int MaxDiagnostics = 20;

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
