using System.Text.Json.Nodes;
using Dreamsign.Contracts;

namespace Dreamsign.Server;

public enum SkillClient
{
    Claude, Codex
}

/// <summary>Installs the Dreamsign Revit Code Mode skill for Claude Code and Codex.</summary>
public static class SkillInstallation
{
    public const string SkillName = "dreamsign-revit-code-mode";
    private const string ResourceName = "Dreamsign.Server.dreamsign-revit-code-mode.SKILL.md";
    private const string BareExecutable = "`Dreamsign.Revit.Mcp.exe";

    /// <summary>Skill text as shipped in skills/, embedded at build time.</summary>
    public static string Source()
    {
        using var stream = typeof(SkillInstallation).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Missing embedded Code Mode skill");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Replaces the bare executable in command examples with its quoted absolute path.</summary>
    public static string Render(string source, string executable)
        => source.Replace(BareExecutable, "`\"" + executable + "\"", StringComparison.Ordinal);

    /// <summary>Claude: CLAUDE_CONFIG_DIR\skills or ~\.claude\skills. Codex: CODEX_HOME\skills or ~\.codex\skills.</summary>
    public static string DefaultRoot(SkillClient client, Func<string, string?> environment, string userProfile)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var (variable, folder) = client switch
        {
            SkillClient.Claude => ("CLAUDE_CONFIG_DIR", ".claude"),
            SkillClient.Codex => ("CODEX_HOME", ".codex"),
            _ => throw new ArgumentOutOfRangeException(nameof(client))
        };
        var configured = environment(variable);
        var home = string.IsNullOrWhiteSpace(configured) ? Path.Combine(userProfile, folder) : configured;
        return Path.Combine(Path.GetFullPath(home), "skills");
    }

    /// <summary>Runs install-skill and returns its one-line result; invalid arguments give INVALID_ARGUMENTS.</summary>
    public static JsonObject Run(string? client, string? skillsDirectory, string executable, Func<string, string?> environment, string userProfile)
    {
        try
        {
            var clients = ParseClients(client);
            if (skillsDirectory is not null && (clients.Length != 1 || !Path.IsPathFullyQualified(skillsDirectory)))
                throw new ArgumentException("--skills-dir requires --client Claude or Codex and an absolute path");
            var text = Render(Source(), executable);
            var installed = new JsonArray();
            foreach (var target in clients)
            {
                var root = skillsDirectory is null ? DefaultRoot(target, environment, userProfile) : Path.GetFullPath(skillsDirectory);
                var (path, backup) = Write(Path.Combine(root, SkillName, "SKILL.md"), text);
                installed.Add(new JsonObject { ["client"] = target.ToString(), ["path"] = path, ["backup"] = backup });
            }
            return new JsonObject { ["success"] = true, ["installed"] = installed };
        }
        catch (ArgumentException e) { return ToolCatalog.Error("INVALID_ARGUMENTS", e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ToolCatalog.Error("STATE_ERROR", e.Message); }
    }

    private static SkillClient[] ParseClients(string? value)
    {
        if (value is null || value.Equals("All", StringComparison.OrdinalIgnoreCase))
            return Enum.GetValues<SkillClient>();
        var match = Enum.GetNames<SkillClient>().FirstOrDefault(n => n.Equals(value, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("Unknown client: Claude, Codex or All expected");
        return [Enum.Parse<SkillClient>(match)];
    }

    private static (string Path, string? Backup) Write(string path, string text)
    {
        string? backup = null;
        if (File.Exists(path))
        {
            if (File.ReadAllText(path) == text)
                return (path, null);
            backup = path + ".bak";
            File.Copy(path, backup, overwrite: true);
        }
        AtomicFile.Write(path, text);
        return (path, backup);
    }
}
