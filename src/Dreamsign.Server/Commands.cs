using System.Text.Json;
using System.Text.Json.Nodes;
using Dreamsign.Contracts;

namespace Dreamsign.Server;

public static class Commands
{
    private static readonly HashSet<string> SingleLine = ["run", "status", "api", "install-skill"];
    private static string Executable => Path.Combine(AppContext.BaseDirectory, "Dreamsign.Revit.Mcp.exe");

    public static async Task<int> RunAsync(CommandOptions options, StateStore store)
    {
        var result = await ExecuteAsync(options, store);
        Console.WriteLine(SingleLine.Contains(options.Command) ? CodeModeCommands.ToLine(result) : result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return CodeModeCommands.ExitCode(result);
    }

    /// <summary>Runs a parsed command; any failure becomes the JSON error of <see cref="CodeModeCommands.ErrorFor"/>.</summary>
    public static async Task<JsonNode> ExecuteAsync(CommandOptions options, StateStore store)
    {
        try
        {
            return await DispatchAsync(options, store);
        }
        catch (Exception e)
        {
            return CodeModeCommands.ErrorFor(e);
        }
    }

    private static async Task<JsonNode> DispatchAsync(CommandOptions options, StateStore store) => options.Command switch
    {
        "run" => await RunScriptAsync(options, store),
        "status" => await CodeModeCommands.StatusAsync(new BridgeRuntime(store, new NamedPipeTransport()), CancellationToken.None),
        "api" => Api(options.Values.GetValueOrDefault("word")),
        "install-skill" => SkillInstallation.Run(options.Values.GetValueOrDefault("client"), options.Values.GetValueOrDefault("skills-dir"),
            Executable, Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
        "migrate-user" => MigrateUser(store),
        "configure" => Configure(options, store),
        "doctor" => await new BridgeRuntime(store, new NamedPipeTransport()).HandleAsync("get_active_document", new()),
        "install" => Installation.Install(options.Values.GetValueOrDefault("plugin-dir") ?? Path.Combine(AppContext.BaseDirectory, "addin"),
            Installation.DefaultManifestDirectory, store.DirectoryPath, options.ReplaceExisting),
        "uninstall" => Installation.Uninstall(Installation.DefaultManifestDirectory, store.DirectoryPath),
        _ => throw new ArgumentException("Unknown command")
    };

    private static async Task<JsonObject> RunScriptAsync(CommandOptions options, StateStore store)
    {
        int maxOutput;
        try
        {
            maxOutput = CodeModeCommands.ParseMaxOutput(options.Values.GetValueOrDefault("max-output"));
        }
        catch (ArgumentException e)
        {
            return ToolCatalog.Error("INVALID_ARGUMENTS", e.Message);
        }
        var mode = options.Values.ContainsKey("preview") ? "preview" : options.Values.ContainsKey("apply") ? "apply" : "read";
        var runtime = new BridgeRuntime(store, new NamedPipeTransport(CodeModeCommands.ClientTimeout));
        return (await CodeModeCommands.RunAsync(options.Require("file"), maxOutput, mode, options.Values.GetValueOrDefault("apply"), runtime, CancellationToken.None)).Result;
    }

    private static JsonObject Api(string? word)
    {
        var signatures = CodeModeCommands.Api(word).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return new JsonObject { ["success"] = true, ["signatures"] = new JsonArray(signatures.Select(s => (JsonNode)s).ToArray()) };
    }

    private static JsonObject MigrateUser(StateStore store)
    {
        UserMigration.RequireStandardUser();
        var sharedServer = LocalSettings.MachineServer() ?? throw new InvalidOperationException("Installez d’abord la version commune à l’ordinateur.");
        return UserMigration.Prepare(Installation.DefaultManifestDirectory, store.DirectoryPath, sharedServer,
            Path.Combine(Installation.MachineManifestDirectory, Installation.ManifestName));
    }

    private static JsonObject Configure(CommandOptions options, StateStore store)
    {
        int? pid = null;
        if (options.Values.TryGetValue("pid", out var value))
            pid = int.TryParse(value, out var parsed) && parsed > 0 ? parsed : throw new ArgumentException("PID must be positive");
        var target = store.SelectDocument(options.Require("document"), options.Require("path"), pid);
        return new JsonObject { ["success"] = true, ["state_file"] = store.StatePath, ["target"] = target.ToJson() };
    }
}
