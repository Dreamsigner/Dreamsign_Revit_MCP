using Dreamsign.Contracts;
using System.Text.Json.Nodes;
using Tomlyn;
using Xunit;

namespace Dreamsign.Tests;

public sealed class ClientIntegrationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "Dreamsign_MCP_" + Guid.NewGuid().ToString("N"));
    private string Exe
    {
        get
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "Dreamsign.Revit.Mcp.exe");
            File.WriteAllText(path, "fixture");
            return path;
        }
    }
    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, true);
    }

    [Fact]
    public void CodexKeepsOtherServersAndBacksUpOriginal()
    {
        var path = Path.Combine(directory, "config.toml");
        var exe = Exe;
        const string original = "# keep this comment\nmodel = \"example\"\n[mcp_servers.other]\ncommand = \"other\"\n[mcp_servers.astra_revit]\ncommand = 'C:\\Old\\Dreamsign.Revit.Mcp.exe'\nargs = [\n 'serve',\n]\n";
        File.WriteAllText(path, original);
        var result = ClientIntegration.Configure(DesktopClient.Codex, path, exe, directory, "modeling");
        Assert.Equal(original, File.ReadAllText(result.Backup!));
        var parsed = Toml.ToModel(File.ReadAllText(path));
        var servers = (Tomlyn.Model.TomlTable)parsed["mcp_servers"];
        Assert.Equal("other", ((Tomlyn.Model.TomlTable)servers["other"])["command"]);
        Assert.Equal(exe, ((Tomlyn.Model.TomlTable)servers["astra_revit"])["command"]);
        Assert.Contains("# keep this comment", File.ReadAllText(path));
        Assert.True(ClientIntegration.Remove(DesktopClient.Codex, path, exe, directory));
        Assert.Contains("[mcp_servers.other]", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(DesktopClient.ClaudeDesktop)]
    [InlineData(DesktopClient.Cursor)]
    public void JsonClientsKeepUnknownSettingsAndDoNotOverwriteForeignEntries(DesktopClient client)
    {
        var exe = Exe;
        var path = Path.Combine(directory, "client.json");
        File.WriteAllText(path, "{\"theme\":\"dark\",\"mcpServers\":{\"other\":{\"command\":\"keep\"}}}");
        ClientIntegration.Configure(client, path, exe, directory, "inspection");
        var parsed = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("dark", parsed["theme"]!.ToString());
        Assert.Equal("keep", parsed["mcpServers"]!["other"]!["command"]!.ToString());
        Assert.True(ClientIntegration.Remove(client, path, exe, directory));
        File.WriteAllText(path, "{\"mcpServers\":{\"dreamsign_revit\":{\"command\":\"foreign.exe\"}}}");
        var before = File.ReadAllText(path);
        Assert.Throws<InvalidOperationException>(() => ClientIntegration.Configure(client, path, exe, directory, "full"));
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public void InvalidTomlIsNeverReplaced()
    {
        var exe = Exe;
        var path = Path.Combine(directory, "broken.toml");
        File.WriteAllText(path, "model = [broken");
        Assert.ThrowsAny<Exception>(() => ClientIntegration.Configure(DesktopClient.Codex, path, exe, directory, "workflow"));
        Assert.Equal("model = [broken", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(".rvt")]
    [InlineData(".RFA")]
    [InlineData(".rte")]
    [InlineData(".rft")]
    public void ExistingNativeRevitDocumentCanBeSelected(string extension)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "Dreamsign_MCP_Document" + extension);
        File.WriteAllText(path, "");
        var store = new StateStore(directory);

        var selected = store.SelectDocument("Dreamsign_MCP_Document", path, 7);

        Assert.Equal(new BridgeTarget("Dreamsign_MCP_Document", path, 7), selected);
        Assert.Equal(selected, store.Target);
    }

    [Fact]
    public void UnsavedMissingAndNonNativeDocumentsCannotReplaceTheTarget()
    {
        Directory.CreateDirectory(directory);
        var project = Path.Combine(directory, "Dreamsign_MCP_Project.rvt");
        var imported = Path.Combine(directory, "Dreamsign_MCP_Reference.ifc");
        File.WriteAllText(project, "");
        File.WriteAllText(imported, "");
        var store = new StateStore(directory);
        var current = store.SelectDocument("Dreamsign_MCP_Project", project);

        Assert.Throws<ArgumentException>(() => store.SelectDocument("New Family", ""));
        Assert.Throws<ArgumentException>(() => store.SelectDocument("Missing Family", Path.Combine(directory, "missing.rfa")));
        Assert.Throws<ArgumentException>(() => store.SelectDocument("Relative Family", "family.rfa"));
        Assert.Throws<ArgumentException>(() => store.SelectDocument("IFC", imported));
        Assert.Equal(current, store.Target);
        Assert.Empty(Directory.EnumerateFiles(directory, "project-state.before-*.json"));
    }
}
