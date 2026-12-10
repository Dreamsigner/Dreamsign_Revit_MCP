using System.Text.Json.Nodes;
using Dreamsign.Contracts;
using Dreamsign.Server;
using Xunit;

namespace Dreamsign.Tests;

public sealed class CodeModeCommandTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "Dreamsign.Tests", Guid.NewGuid().ToString("N"));
    private static readonly BridgeTarget Target = new("ExampleProject", @"C:\Projects\ExampleProject.rvt");

    public CodeModeCommandTests() => Directory.CreateDirectory(directory);

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, true);
    }

    private BridgeRuntime Runtime(IBridgeTransport transport)
    {
        var store = new StateStore(Path.Combine(directory, "data"));
        store.Configure(Target);
        return new BridgeRuntime(store, transport);
    }

    private static FakeTransport Bridge(Func<string, JsonObject, JsonObject> reply) => new((op, a, t) => Task.FromResult(op == "get_active_document"
        ? new JsonObject { ["success"] = true, ["document"] = Target.Document, ["path"] = Target.Path, ["bridge_version"] = ToolCatalog.Version, ["revision"] = 3, ["document_token"] = "tok", ["pid"] = 7 }
        : reply(op, a)), [7]);

    private string Script(string name, string text)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Theory]
    [InlineData(".rvt")]
    [InlineData(".rfa")]
    [InlineData(".rte")]
    [InlineData(".rft")]
    public async Task ConfigureAndRunUseTheExactNativeDocumentPath(string extension)
    {
        const string title = "Dreamsign_MCP_Document";
        var path = Path.Combine(directory, title + extension);
        File.WriteAllText(path, "");
        var store = new StateStore(Path.Combine(directory, "data"));
        var configure = CommandOptions.Parse(["configure", "--document", title, "--path", path, "--pid", "7"]);
        Assert.Equal(0, await Commands.RunAsync(configure, store));

        var activePath = path;
        var transport = new FakeTransport((op, a, target) => Task.FromResult(op == "get_active_document"
            ? new JsonObject { ["success"] = true, ["document"] = title, ["path"] = activePath, ["pid"] = 7, ["bridge_version"] = ToolCatalog.Version }
            : new JsonObject { ["success"] = true }), [7]);
        var runtime = new BridgeRuntime(store, transport);
        var script = Script("inspect.csx", "return Doc.Title;");

        var (_, exitCode) = await CodeModeCommands.RunAsync(script, 8000, runtime, CancellationToken.None);
        Assert.Equal(0, exitCode);
        var call = Assert.Single(transport.Calls, c => c.Operation == "run_script");
        Assert.Equal(new BridgeTarget(title, path, 7), call.Target);

        activePath = Path.Combine(directory, "Other", title + extension);
        var (wrongDocument, wrongDocumentExitCode) = await CodeModeCommands.RunAsync(script, 8000, runtime, CancellationToken.None);
        Assert.Equal(1, wrongDocumentExitCode);
        Assert.Equal("TARGET_UNAVAILABLE", wrongDocument["code"]!.GetValue<string>());
        Assert.Single(transport.Calls, c => c.Operation == "run_script");
    }

    [Fact]
    public async Task CommandFailuresAreReturnedAsJsonErrors()
    {
        var data = Path.Combine(directory, "unconfigured");
        var status = CommandOptions.Parse(["status", "--data-dir", data]);

        var missing = await Commands.ExecuteAsync(status, new StateStore(data));
        Assert.Equal("STATE_ERROR", missing["code"]!.GetValue<string>());

        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "project-state.json"), "{}");
        var corrupt = await Commands.ExecuteAsync(status, new StateStore(data));
        Assert.False(corrupt["success"]!.GetValue<bool>());
        Assert.Equal("INTERNAL_ERROR", corrupt["code"]!.GetValue<string>());
        Assert.StartsWith(nameof(NullReferenceException), corrupt["message"]!.GetValue<string>());

        var run = CommandOptions.Parse(["run", Script("corrupt.csx", "return 1;"), "--data-dir", data]);
        var script = await Commands.ExecuteAsync(run, new StateStore(data));
        Assert.Equal("INTERNAL_ERROR", script["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task RunSendsScriptSourceInReadMode()
    {
        var fake = Bridge((op, a) => new JsonObject { ["success"] = true, ["output"] = new JsonArray(1), ["truncated"] = false });
        var source = "Out.Count(\"walls\", Elements<Wall>().Count());";

        var (result, exitCode) = await CodeModeCommands.RunAsync(Script("count.csx", source), ToolCatalog.ScriptMaxOutputDefault, Runtime(fake), CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(result["success"]!.GetValue<bool>());
        var call = Assert.Single(fake.Calls, c => c.Operation == "run_script");
        Assert.Equal(source, call.Arguments["source"]!.GetValue<string>());
        Assert.Equal("read", call.Arguments["mode"]!.GetValue<string>());
        Assert.Equal(8000, call.Arguments["max_output"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("preview", null)]
    [InlineData("apply", "plan-123")]
    public async Task RunSendsRequestedModeAndPlan(string mode, string? planId)
    {
        var fake = Bridge((op, a) => new JsonObject { ["success"] = true });
        var (result, exitCode) = await CodeModeCommands.RunAsync(Script("edit.csx", "return 1;"), 300, mode, planId, Runtime(fake), CancellationToken.None);
        Assert.Equal(0, exitCode);
        Assert.True(result["success"]!.GetValue<bool>());
        var call = Assert.Single(fake.Calls, c => c.Operation == "run_script");
        Assert.Equal(mode, call.Arguments["mode"]!.GetValue<string>());
        Assert.Equal(planId, call.Arguments["plan_id"]?.GetValue<string>());
    }

    [Fact]
    public void RunOptionsRejectConflictingOrInvalidModes()
    {
        Assert.True(CommandOptions.Parse(["run", "a.csx", "--preview", "--max-output", "300"]).Values.ContainsKey("preview"));
        Assert.Equal("id", CommandOptions.Parse(["run", "a.csx", "--apply", "id"]).Values["apply"]);
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["run", "a.csx", "--preview", "--apply", "id"]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["run", "a.csx", "--apply"]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["run", "a.csx", "--apply", " "]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["run", "a.csx", "--preview", "--preview"]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["status", "--preview"]));
    }

    [Fact]
    public void ScriptSchemaRequiresPlanOnlyForApply()
    {
        var schema = ToolCatalog.Get("run_script").Schema;
        SchemaValidator.Validate(new JsonObject { ["source"] = "x", ["mode"] = "apply", ["plan_id"] = "id" }, schema);
        Assert.Throws<ArgumentException>(() => SchemaValidator.Validate(new JsonObject { ["source"] = "x", ["mode"] = "apply" }, schema));
        Assert.Throws<ArgumentException>(() => SchemaValidator.Validate(new JsonObject { ["source"] = "x", ["mode"] = "read", ["plan_id"] = "id" }, schema));
    }

    [Fact]
    public async Task RunRejectsMissingEmptyOrOversizedFile()
    {
        var fake = Bridge((op, a) => throw new InvalidOperationException("Must not reach transport"));
        var runtime = Runtime(fake);
        var paths = new[]
        {
            Path.Combine(directory, "missing.csx"),
            Script("empty.csx", ""),
            Script("blank.csx", "  \r\n "),
            Script("large.csx", new string('a', ToolCatalog.ScriptSourceBytes + 1))
        };

        foreach (var path in paths)
        {
            var (result, exitCode) = await CodeModeCommands.RunAsync(path, 8000, runtime, CancellationToken.None);
            Assert.Equal(1, exitCode);
            Assert.Equal("INVALID_ARGUMENTS", result["code"]!.GetValue<string>());
        }
        Assert.Empty(fake.Calls);
    }

    [Theory]
    [InlineData("255")]
    [InlineData("100001")]
    [InlineData("abc")]
    public void RunRejectsMaxOutputOutsideRange(string value)
        => Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["run", "a.csx", "--max-output", value]));

    [Fact]
    public void CodeModeOptionsAreParsed()
    {
        var run = CommandOptions.Parse(["run", "a.csx", "--max-output", "256"]);
        Assert.Equal("run", run.Command);
        Assert.Equal("a.csx", run.Values["file"]);
        Assert.Equal("256", run.Values["max-output"]);
        Assert.Equal("ToM", CommandOptions.Parse(["api", "ToM"]).Values["word"]);
        Assert.False(CommandOptions.Parse(["api"]).Values.ContainsKey("word"));
        Assert.Equal("status", CommandOptions.Parse(["status"]).Command);
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["run"]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["status", "--max-output", "300"]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["doctor", "extra"]));
    }

    [Fact]
    public async Task RunPropagatesBridgeUnavailableWithExitCodeOne()
    {
        var dropped = Bridge((op, a) => ToolCatalog.Error("BRIDGE_UNAVAILABLE", "Revit 2027 bridge not reachable"));
        var (result, exitCode) = await CodeModeCommands.RunAsync(Script("a.csx", "return 1;"), 8000, Runtime(dropped), CancellationToken.None);
        Assert.Equal(1, exitCode);
        Assert.Equal("BRIDGE_UNAVAILABLE", result["code"]!.GetValue<string>());

        var noRevit = new FakeTransport((op, a, t) => throw new InvalidOperationException("No instance"), []);
        var (missing, missingExit) = await CodeModeCommands.RunAsync(Script("b.csx", "return 1;"), 8000, Runtime(noRevit), CancellationToken.None);
        Assert.Equal(1, missingExit);
        Assert.Equal("TARGET_UNAVAILABLE", missing["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task StatusReturnsCompactDocumentIdentity()
    {
        var status = await CodeModeCommands.StatusAsync(Runtime(Bridge((op, a) => throw new InvalidOperationException())), CancellationToken.None);

        Assert.True(status["success"]!.GetValue<bool>());
        Assert.Equal(Target.Document, status["document"]!.GetValue<string>());
        Assert.Equal(3, status["revision"]!.GetValue<int>());
        Assert.Equal("tok", status["document_token"]!.GetValue<string>());
        Assert.Null(status["pid"]);
    }

    [Fact]
    public async Task StatusListsTheOpenDocumentsOfTheSession()
    {
        var documents = new JsonArray(
            new JsonObject { ["title"] = Target.Document, ["path"] = Target.Path, ["active"] = true, ["is_family"] = false },
            new JsonObject { ["title"] = "Door", ["path"] = @"C:\Families\Door.rfa", ["active"] = false, ["is_family"] = true });
        var fake = new FakeTransport((op, a, t) => Task.FromResult(new JsonObject
        {
            ["success"] = true,
            ["document"] = Target.Document,
            ["path"] = Target.Path,
            ["bridge_version"] = ToolCatalog.Version,
            ["revision"] = 3,
            ["document_token"] = "tok",
            ["documents"] = documents.DeepClone(),
            ["documents_truncated"] = false
        }), [7]);

        var status = await CodeModeCommands.StatusAsync(Runtime(fake), CancellationToken.None);

        Assert.Equal(documents.ToJsonString(), status["documents"]!.ToJsonString());
        Assert.False(status["documents_truncated"]!.GetValue<bool>());
        Assert.DoesNotContain('\n', CodeModeCommands.ToLine(status));
    }

    [Fact]
    public void ApiListsTheMultiDocumentHelpers()
    {
        var all = CodeModeCommands.Api(null).Split('\n');

        Assert.Contains("IReadOnlyList<Document> Docs", all);
        Assert.Contains("Document DocByTitle(string title)", all);
        Assert.Contains("Document Open(string path)", all);
    }

    [Fact]
    public void ApiFiltersHelperSignatures()
    {
        var all = CodeModeCommands.Api(null).Split('\n');
        var filtered = CodeModeCommands.Api("tom").Split('\n');

        Assert.Contains(all, line => line.StartsWith("double ToM(", StringComparison.Ordinal));
        Assert.NotEmpty(filtered);
        Assert.All(filtered, line => Assert.Contains("ToM", line, StringComparison.OrdinalIgnoreCase));
        Assert.True(filtered.Length < all.Length);
    }

    [Fact]
    public void RunOutputIsSingleLineJson()
    {
        var result = ScriptLikeResult();

        var line = CodeModeCommands.ToLine(result);

        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain('\r', line);
        Assert.Equal("a\nb", JsonNode.Parse(line)!["output"]![0]!.GetValue<string>());
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("99999999999")]
    [InlineData("-300")]
    [InlineData("255")]
    public void MaxOutputParsingRejectsInvalidValues(string value)
        => Assert.Throws<ArgumentException>(() => CodeModeCommands.ParseMaxOutput(value));

    [Fact]
    public void MaxOutputParsingDefaultsAndAcceptsRange()
    {
        Assert.Equal(ToolCatalog.ScriptMaxOutputDefault, CodeModeCommands.ParseMaxOutput(null));
        Assert.Equal(300, CodeModeCommands.ParseMaxOutput("300"));
    }

    [Theory]
    [InlineData('"')]
    [InlineData('é')]
    public async Task RunRejectsScriptTooLargeOnceEncoded(char filler)
    {
        var fake = Bridge((op, a) => throw new InvalidOperationException("Must not reach transport"));
        var source = "return \"" + new string(filler, 60000) + "\";";
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(source) <= ToolCatalog.ScriptSourceBytes);

        var (result, exitCode) = await CodeModeCommands.RunAsync(Script("encoded.csx", source), 8000, Runtime(fake), CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("INVALID_ARGUMENTS", result["code"]!.GetValue<string>());
        Assert.Contains("too large once encoded", result["message"]!.GetValue<string>());
        Assert.DoesNotContain(fake.Calls, c => c.Operation == "run_script");
    }

    [Fact]
    public void ScriptTimeoutsAreOrdered()
    {
        Assert.True(ToolCatalog.ScriptWaitSeconds > ToolCatalog.ScriptExecutionSeconds);
        Assert.True(ToolCatalog.ScriptClientTimeoutSeconds > ToolCatalog.ScriptCompileBudgetSeconds + ToolCatalog.ScriptWaitSeconds + ToolCatalog.ScriptPipeMarginSeconds);
        Assert.Equal(TimeSpan.FromSeconds(ToolCatalog.ScriptClientTimeoutSeconds), CodeModeCommands.ClientTimeout);
    }

    private static JsonObject ScriptLikeResult() => new() { ["success"] = true, ["output"] = new JsonArray("a\nb"), ["truncated"] = false };
}
