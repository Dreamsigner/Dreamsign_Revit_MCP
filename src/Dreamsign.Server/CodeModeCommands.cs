using System.Text.Json;
using System.Text.Json.Nodes;
using Dreamsign.Contracts;

namespace Dreamsign.Server;

/// <summary>Command-line entry points of Dreamsign Revit Code Mode: run a script, report status, list helpers.</summary>
public static class CodeModeCommands
{
    private static readonly string[] StatusFields = ["success", "document", "path", "revision", "document_token", "bridge_version", "documents", "documents_truncated"];
    private static readonly Lazy<string[]> ApiLines = new(LoadApi);

    /// <summary>Pipe client timeout for run: longer than the add-in's compile budget, wait and pipe margin.</summary>
    public static TimeSpan ClientTimeout { get; } = TimeSpan.FromSeconds(ToolCatalog.ScriptClientTimeoutSeconds);

    /// <summary>Parses --max-output; null gives the default. Throws <see cref="ArgumentException"/> for any other invalid value.</summary>
    public static int ParseMaxOutput(string? value)
    {
        if (value is null)
            return ToolCatalog.ScriptMaxOutputDefault;
        if (!int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var cap)
            || cap < ToolCatalog.ScriptMaxOutputMin || cap > ToolCatalog.ScriptMaxOutputMax)
            throw new ArgumentException($"--max-output must be an integer from {ToolCatalog.ScriptMaxOutputMin} to {ToolCatalog.ScriptMaxOutputMax}");
        return cap;
    }

    public static async Task<(JsonObject Result, int ExitCode)> RunAsync(string scriptPath, int maxOutput, BridgeRuntime runtime, CancellationToken ct)
        => await RunAsync(scriptPath, maxOutput, "read", null, runtime, ct);

    public static async Task<(JsonObject Result, int ExitCode)> RunAsync(string scriptPath, int maxOutput, string mode, string? planId, BridgeRuntime runtime, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        JsonObject result;
        try
        {
            if (mode is not ("read" or "preview" or "apply") || (mode == "apply" ? string.IsNullOrWhiteSpace(planId) : planId is not null))
                throw new ArgumentException("Invalid script mode or plan ID");
            var source = ReadScript(scriptPath);
            if (maxOutput < ToolCatalog.ScriptMaxOutputMin || maxOutput > ToolCatalog.ScriptMaxOutputMax)
                throw new ArgumentException($"max_output must be from {ToolCatalog.ScriptMaxOutputMin} to {ToolCatalog.ScriptMaxOutputMax}");
            var arguments = new JsonObject { ["source"] = source, ["mode"] = mode, ["max_output"] = maxOutput };
            if (planId is not null)
                arguments["plan_id"] = planId;
            var encoded = NamedPipeTransport.EncodedRequestBytes("run_script", arguments, runtime.Target);
            if (encoded > ToolCatalog.RequestBytes)
                throw new ArgumentException($"Script too large once encoded ({encoded} bytes > {ToolCatalog.RequestBytes})");
            result = await runtime.HandleAsync("run_script", arguments, ct);
        }
        catch (Exception e) { result = ErrorFor(e); }
        return (result, ExitCode(result));
    }

    /// <summary>The JSON error of a failed command: invalid arguments, local state or bridge failure, or an unexpected error.</summary>
    public static JsonObject ErrorFor(Exception e) => e switch
    {
        ArgumentException => ToolCatalog.Error("INVALID_ARGUMENTS", e.Message),
        IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or System.Xml.XmlException => ToolCatalog.Error("STATE_ERROR", e.Message),
        _ => ToolCatalog.Error("INTERNAL_ERROR", e.GetType().Name + ": " + e.Message)
    };

    public static async Task<JsonObject> StatusAsync(BridgeRuntime runtime, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var active = await runtime.HandleAsync("get_active_document", new JsonObject(), ct);
        if (active["success"]?.GetValue<bool>() != true)
            return active;
        var status = new JsonObject();
        foreach (var field in StatusFields)
            status[field] = active[field]?.DeepClone();
        return status;
    }

    /// <summary>Helper signatures containing <paramref name="filter"/> (case-insensitive), one per line; all of them without a filter.</summary>
    public static string Api(string? filter)
        => string.Join('\n', ApiLines.Value.Where(line => string.IsNullOrWhiteSpace(filter) || line.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)));

    public static string ToLine(JsonNode result) => result.ToJsonString();

    public static int ExitCode(JsonNode result) => result is JsonObject obj && obj["success"]?.GetValue<bool>() == false ? 1 : 0;

    private static string ReadScript(string scriptPath)
    {
        if (string.IsNullOrWhiteSpace(scriptPath))
            throw new ArgumentException("Script file required");
        var path = Path.GetFullPath(scriptPath);
        if (!File.Exists(path))
            throw new ArgumentException("Script file not found: " + path);
        if (new FileInfo(path).Length > ToolCatalog.ScriptSourceBytes)
            throw new ArgumentException($"Script exceeds {ToolCatalog.ScriptSourceBytes / 1024} KiB");
        var source = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(source))
            throw new ArgumentException("Script file is empty");
        return source;
    }

    private static string[] LoadApi()
    {
        using var stream = typeof(ToolCatalog).Assembly.GetManifestResourceStream("Dreamsign.Contracts.code-mode-api.txt")
            ?? throw new InvalidOperationException("Missing embedded Code Mode API list");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
