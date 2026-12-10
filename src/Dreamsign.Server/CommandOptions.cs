namespace Dreamsign.Server;

public sealed record CommandOptions(string Command, string DataDirectory, IReadOnlyDictionary<string, string> Values, bool ReplaceExisting)
{
    public string Require(string key) => Values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("Missing --" + key);
    public static CommandOptions Parse(string[] args)
    {
        if (args.Length == 0 || args[0] == "help" || args.Contains("--help", StringComparer.Ordinal))
            return new("help", "", new Dictionary<string, string>(), false);
        var command = args[0];
        if (!new[] { "configure", "doctor", "install", "uninstall", "migrate-user", "run", "status", "api", "install-skill" }.Contains(command))
            throw new ArgumentException("Unknown command: " + command);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var first = 1;
        if (command is "run" or "api" && first < args.Length && !args[first].StartsWith("--", StringComparison.Ordinal))
            values[command == "run" ? "file" : "word"] = args[first++];
        if (command == "run" && !values.ContainsKey("file"))
            throw new ArgumentException("run requires a script file: run FILE.csx");
        var replace = ReadOptions(args, first, values);
        CheckOptions(command, values, replace);
        var dir = values.GetValueOrDefault("data-dir") ?? Environment.GetEnvironmentVariable("DREAMSIGN_MCP_DATA_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DreamsignRevitMCP");
        return new(command, Path.GetFullPath(dir), values, replace);
    }

    /// <summary>Reads --name value pairs and the --preview and --replace-existing flags; returns whether --replace-existing was given.</summary>
    private static bool ReadOptions(string[] args, int first, Dictionary<string, string> values)
    {
        var replace = false;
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
            if (!new[] { "data-dir", "document", "path", "pid", "plugin-dir", "client", "max-output", "skills-dir", "apply" }.Contains(key) || i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("Invalid option: " + args[i]);
            if (!values.TryAdd(key, args[++i]))
                throw new ArgumentException("Duplicate option: " + key);
        }
        return replace;
    }

    private static void CheckOptions(string command, Dictionary<string, string> values, bool replace)
    {
        var allowed = command switch
        {
            "configure" => new[] { "data-dir", "document", "path", "pid" },
            "install" => new[] { "data-dir", "plugin-dir" },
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
    }
}
