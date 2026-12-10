using System.Text.Json.Nodes;

namespace Dreamsign.Contracts;

public sealed record ToolDefinition(string Name, JsonObject Schema);

public static class ToolCatalog
{
    public const string Version = "0.7.0";
    /// <summary>Oldest add-in whose run_script protocol this command line supports.</summary>
    public const string MinimumBridgeVersion = "0.7.0";
    public const string TestProjectPrefix = "Dreamsign_MCP_";
    public const string PipePrefix = "AstraRevitBridge-2027-";
    public const int RequestBytes = 262144, ResponseBytes = 1048576;
    public const int ScriptMaxOutputDefault = 8000, ScriptMaxOutputMin = 256, ScriptMaxOutputMax = 100000, ScriptSourceBytes = 204800;
    /// <summary>run_script timing: compile on the pipe thread, then the add-in waits for the Revit thread; the client outlasts both plus a margin.</summary>
    public const int ScriptCompileBudgetSeconds = 20, ScriptExecutionSeconds = 90, ScriptWaitSeconds = 110, ScriptPipeMarginSeconds = 15, ScriptClientTimeoutSeconds = 150;
    private static readonly IReadOnlyDictionary<string, ToolDefinition> Definitions = Load();
    /// <summary>Bridge operations: get_active_document (target discovery, status, doctor) and run_script.</summary>
    public static IReadOnlyList<string> Operations { get; } = [.. Definitions.Keys];
    private static Dictionary<string, ToolDefinition> Load()
    {
        using var stream = typeof(ToolCatalog).Assembly.GetManifestResourceStream("Dreamsign.Contracts.tool-catalog.json")
            ?? throw new InvalidOperationException("Missing embedded tool catalogue");
        return JsonNode.Parse(stream)!.AsArray().Select(n => new ToolDefinition(n!["name"]!.GetValue<string>(), n["inputSchema"]!.AsObject()))
            .ToDictionary(t => t.Name, StringComparer.Ordinal);
    }
    /// <summary>The shared definition of <paramref name="name"/>; its schema must not be modified.</summary>
    public static ToolDefinition Get(string name) => Definitions.TryGetValue(name, out var definition) ? definition
        : throw new ArgumentException("Unknown tool: " + name);
    public static JsonObject Error(string code, string message) => new() { ["success"] = false, ["code"] = code, ["message"] = message };
}
