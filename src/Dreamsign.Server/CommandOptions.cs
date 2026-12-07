using Dreamsign.Contracts;

namespace Dreamsign.Server;

public sealed record CommandOptions(string Command, string DataDirectory, string Profile, IReadOnlyDictionary<string, string> Values, bool ReplaceExisting)
{
    public string Require(string key) => Values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("Missing --" + key);
    public static CommandOptions Parse(string[] args)
    {
        if (args.Contains("--help", StringComparer.Ordinal))
            return new("help", "", "workflow", new Dictionary<string, string>(), false);
        var command = args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal) ? args[0] : "serve";
        if (!new[] { "serve", "configure", "doctor", "install", "uninstall", "catalog", "connect", "migrate-user", "setup-install", "setup-rollback", "setup-commit", "setup-uninstall", "run", "status", "api", "install-skill" }.Contains(command))
            throw new ArgumentException("Unknown command: " + command);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var replace = false;
        var first = command == "serve" && (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal)) ? 0 : 1;
        if (command is "run" or "api" && first < args.Length && !args[first].StartsWith("--", StringComparison.Ordinal))
            values[command == "run" ? "file" : "word"] = args[first++];
        if (command == "run" && !values.ContainsKey("file"))
            throw new ArgumentException("run requires a script file: run FILE.csx");
        for (var i = first; i < args.Length; i++)
        {
            if (args[i] == "--replace-existing")
            {
                if (replace)
                    throw new ArgumentException("Duplicate --replace-existing");
                replace = true;
                continue;
            }
            if (args[i] == "--preview")
            {
                if (!values.TryAdd("preview", "true"))
                    throw new ArgumentException("Duplicate --preview");
                continue;
            }
            var key = args[i].StartsWith("--", StringComparison.Ordinal) ? args[i][2..] : "";
            if (!new[] { "data-dir", "profile", "document", "path", "pid", "plugin-dir", "manifest-dir", "client", "max-output", "skills-dir", "apply" }.Contains(key) || i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("Invalid option: " + args[i]);
            if (!values.TryAdd(key, args[++i]))
                throw new ArgumentException("Duplicate option: " + key);
        }
        var allowed = command switch
        {
            "configure" => new[] { "data-dir", "document", "path", "pid" },
            "install" => new[] { "data-dir", "plugin-dir" },
            "serve" or "catalog" => ["data-dir", "profile"],
            "connect" => ["data-dir", "profile", "client"],
            "setup-install" or "setup-rollback" or "setup-uninstall" => ["data-dir", "manifest-dir"],
            "run" => ["data-dir", "file", "max-output", "preview", "apply"],
            "api" => ["word"],
            "install-skill" => ["client", "skills-dir"],
            _ => ["data-dir"]
        };
        if (values.Keys.Any(k => !allowed.Contains(k)) || (replace && command != "install"))
            throw new ArgumentException("Option does not apply to this command");
        if (values.ContainsKey("preview") && values.ContainsKey("apply"))
            throw new ArgumentException("--preview and --apply cannot be combined");
        if (values.TryGetValue("apply", out var planId) && string.IsNullOrWhiteSpace(planId))
            throw new ArgumentException("--apply requires a plan ID");
        if (values.TryGetValue("max-output", out var maxOutput))
            _ = CodeModeCommands.ParseMaxOutput(maxOutput);
        var profile = values.GetValueOrDefault("profile") ?? Environment.GetEnvironmentVariable("ASTRA_MCP_PROFILE") ?? "workflow";
        _ = ToolCatalog.ForProfile(profile);
        var dir = values.GetValueOrDefault("data-dir") ?? Environment.GetEnvironmentVariable("DREAMSIGN_MCP_DATA_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DreamsignRevitMCP");
        return new(command, Path.GetFullPath(dir), profile, values, replace);
    }
}
