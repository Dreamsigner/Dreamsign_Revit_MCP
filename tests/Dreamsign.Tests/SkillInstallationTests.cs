using System.Text.Json.Nodes;
using Dreamsign.Contracts;
using Dreamsign.Server;
using Xunit;

namespace Dreamsign.Tests;

public sealed class SkillInstallationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "Dreamsign.Tests", Guid.NewGuid().ToString("N"));
    private readonly string executable;

    public SkillInstallationTests()
    {
        Directory.CreateDirectory(directory);
        executable = Path.Combine(directory, "Program Files", "Dreamsign.Revit.Mcp.exe");
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, true);
    }

    private string Root(string name) => Path.Combine(directory, name);

    private static string? NoEnvironment(string name) => null;

    private JsonObject Install(string? client, string? skillsDir, Func<string, string?>? environment = null)
        => SkillInstallation.Run(client, skillsDir, executable, environment ?? NoEnvironment, Root("profile"));

    [Fact]
    public void InstallWritesSkillWithAbsoluteQuotedExecutable()
    {
        var root = Root("claude-skills");

        var result = Install("Claude", root);

        Assert.True(result["success"]!.GetValue<bool>());
        var entry = Assert.Single(result["installed"]!.AsArray())!.AsObject();
        var path = Path.Combine(root, "dreamsign-revit-code-mode", "SKILL.md");
        Assert.Equal("Claude", entry["client"]!.GetValue<string>());
        Assert.Equal(path, entry["path"]!.GetValue<string>());
        Assert.Null(entry["backup"]);
        var text = File.ReadAllText(path);
        Assert.Contains("name: dreamsign-revit-code-mode", text, StringComparison.Ordinal);
        Assert.Contains("`\"" + executable + "\" status`", text, StringComparison.Ordinal);
        Assert.DoesNotContain("`Dreamsign.Revit.Mcp.exe", text, StringComparison.Ordinal);
    }

    [Fact]
    public void EmbeddedSourceMatchesRepositorySkill()
    {
        var repository = File.ReadAllText(Path.Combine(ArchitectureTests.RepositoryRoot(), "skills", "dreamsign-revit-code-mode", "SKILL.md"));

        Assert.Equal(repository, SkillInstallation.Source());
    }

    [Fact]
    public void InstallBacksUpDifferentSkill()
    {
        var root = Root("codex-skills");
        var path = Path.Combine(root, "dreamsign-revit-code-mode", "SKILL.md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "old skill");

        var result = Install("Codex", root);

        var entry = Assert.Single(result["installed"]!.AsArray())!.AsObject();
        Assert.Equal(path + ".bak", entry["backup"]!.GetValue<string>());
        Assert.Equal("old skill", File.ReadAllText(path + ".bak"));
        Assert.Contains(executable, File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void InstallLeavesIdenticalSkillUntouched()
    {
        var root = Root("same");
        Install("Claude", root);
        var path = Path.Combine(root, "dreamsign-revit-code-mode", "SKILL.md");
        var written = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, written);

        var result = Install("Claude", root);

        var entry = Assert.Single(result["installed"]!.AsArray())!.AsObject();
        Assert.Null(entry["backup"]);
        Assert.False(File.Exists(path + ".bak"));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void InstallAllUsesClientEnvironmentRoots()
    {
        var claude = Root("claude-config");
        var codex = Root("codex-home");
        var environment = new Dictionary<string, string> { ["CLAUDE_CONFIG_DIR"] = claude, ["CODEX_HOME"] = codex };

        var result = Install(null, null, name => environment.GetValueOrDefault(name));

        var paths = result["installed"]!.AsArray().Select(e => (e!["client"]!.GetValue<string>(), e["path"]!.GetValue<string>())).ToArray();
        Assert.Equal([
            ("Claude", Path.Combine(claude, "skills", "dreamsign-revit-code-mode", "SKILL.md")),
            ("Codex", Path.Combine(codex, "skills", "dreamsign-revit-code-mode", "SKILL.md"))], paths);
        Assert.All(paths, p => Assert.True(File.Exists(p.Item2)));
    }

    [Fact]
    public void DefaultRootsFallBackToUserProfile()
    {
        var profile = Root("profile");

        Assert.Equal(Path.Combine(profile, ".claude", "skills"), SkillInstallation.DefaultRoot(SkillClient.Claude, NoEnvironment, profile));
        Assert.Equal(Path.Combine(profile, ".codex", "skills"), SkillInstallation.DefaultRoot(SkillClient.Codex, n => n == "CODEX_HOME" ? " " : null, profile));
    }

    [Theory]
    [InlineData("Cursor", null)]
    [InlineData("ClaudeDesktop", null)]
    [InlineData("Claude", "relative\\skills")]
    [InlineData("All", "ABSOLUTE")]
    [InlineData(null, "ABSOLUTE")]
    public void InstallRejectsUnknownClientOrInvalidSkillsDir(string? client, string? skillsDir)
    {
        var dir = skillsDir == "ABSOLUTE" ? Root("absolute") : skillsDir;

        var result = Install(client, dir);

        Assert.False(result["success"]!.GetValue<bool>());
        Assert.Equal("INVALID_ARGUMENTS", result["code"]!.GetValue<string>());
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
    }

    [Fact]
    public void ParseAcceptsInstallSkillOptions()
    {
        var options = CommandOptions.Parse(["install-skill", "--client", "Codex", "--skills-dir", @"C:\Skills"]);

        Assert.Equal("install-skill", options.Command);
        Assert.Equal("Codex", options.Values["client"]);
        Assert.Equal(@"C:\Skills", options.Values["skills-dir"]);
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["install-skill", "--profile", "full"]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["run", "a.csx", "--skills-dir", @"C:\Skills"]));
    }

    [Fact]
    public void HelpDocumentsInstallSkill()
        => Assert.Contains("install-skill", Program.Help, StringComparison.Ordinal);

    [Theory]
    [InlineData]
    [InlineData("help")]
    [InlineData("status", "--help")]
    public void HelpIsTheDefaultCommand(params string[] args)
        => Assert.Equal("help", CommandOptions.Parse(args).Command);
}
