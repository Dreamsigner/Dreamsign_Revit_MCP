using System.Text.Json;
using System.Text.Json.Nodes;
using Dreamsign.Contracts;
using Dreamsign.Server;
using Xunit;

namespace Dreamsign.Tests;

public sealed class LiveRevitFactAttribute : FactAttribute
{
    public LiveRevitFactAttribute(string? requiredVariable = null)
    {
        if (Environment.GetEnvironmentVariable("DREAMSIGN_RUN_REVIT_TESTS") != "1")
            Skip = "Opt-in only: requires the matching Revit bridge and a dedicated saved Dreamsign_MCP_* project";
        else if (requiredVariable is not null && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(requiredVariable)))
            Skip = $"Requires {requiredVariable}";
    }
}

public sealed class LiveRevitTests
{
    [LiveRevitFact("DREAMSIGN_REVIT_MASS_TEMPLATE")]
    public async Task CodeModePreviewsAVerticalLoadableMassSurfaceAndRollsItBack()
    {
        var template = Environment.GetEnvironmentVariable("DREAMSIGN_REVIT_MASS_TEMPLATE")
            ?? throw new InvalidOperationException("Set DREAMSIGN_REVIT_MASS_TEMPLATE to the conceptual mass template");
        var data = Environment.GetEnvironmentVariable("DREAMSIGN_REVIT_TEST_DATA_DIR")
            ?? throw new InvalidOperationException("DREAMSIGN_REVIT_TEST_DATA_DIR must point to a configured test target");
        var store = new StateStore(data);
        Assert.StartsWith(ToolCatalog.TestProjectPrefix, store.Target.Document);
        Assert.StartsWith(ToolCatalog.TestProjectPrefix, Path.GetFileNameWithoutExtension(store.Target.Path));
        var runtime = new BridgeRuntime(store, new NamedPipeTransport(CodeModeCommands.ClientTimeout));
        var name = ToolCatalog.TestProjectPrefix + Guid.NewGuid().ToString("N");
        var script = $$"""
            var points = new[] {
                new XYZ(M(13), M(7), M(2)), new XYZ(M(15), M(7), M(2)),
                new XYZ(M(15), M(7), M(4)), new XYZ(M(14), M(7), M(5)),
                new XYZ(M(13), M(7), M(5))
            };
            var outline = new CurveLoop();
            for (var i = 0; i < points.Length; i++)
                outline.Append(Line.CreateBound(points[i], points[(i + 1) % points.Length]));
            var instance = CreateMassSurface("{{name}}", {{JsonSerializer.Serialize(template)}}, outline);
            return instance.Symbol.Family.IsConceptualMassFamily && !instance.Symbol.Family.IsInPlace;
            """;
        var preview = await runtime.HandleAsync("run_script", new JsonObject { ["source"] = script, ["mode"] = "preview" });
        Assert.True(preview["success"]?.GetValue<bool>(), preview.ToJsonString());
        Assert.True(preview["return"]!.GetValue<bool>());
        Assert.False(preview["changes_applied"]!.GetValue<bool>());
        Assert.True(ActiveChanges(preview)["created"]!.GetValue<int>() > 0);

        var read = await runtime.HandleAsync("run_script", new JsonObject
        {
            ["source"] = $$"""return Elements<Family>().Any(family => family.Name == "{{name}}");""",
            ["mode"] = "read"
        });
        Assert.True(read["success"]?.GetValue<bool>(), read.ToJsonString());
        Assert.False(read["return"]!.GetValue<bool>());
    }

    [LiveRevitFact]
    public async Task CodeModePreviewRollsBackAndApplyConsumesThePlan()
    {
        var data = Environment.GetEnvironmentVariable("DREAMSIGN_REVIT_TEST_DATA_DIR")
            ?? throw new InvalidOperationException("DREAMSIGN_REVIT_TEST_DATA_DIR must point to a configured test target");
        var store = new StateStore(data);
        Assert.StartsWith(ToolCatalog.TestProjectPrefix, store.Target.Document);
        Assert.StartsWith(ToolCatalog.TestProjectPrefix, Path.GetFileNameWithoutExtension(store.Target.Path));
        var runtime = new BridgeRuntime(store, new NamedPipeTransport(CodeModeCommands.ClientTimeout));
        var name = ToolCatalog.TestProjectPrefix + Guid.NewGuid().ToString("N");
        var writer = InTransaction($$"""
            var level = Level.Create(Doc, M(321.123));
            level.Name = "{{name}}";
            """);

        var original = await CodeModeCommands.StatusAsync(runtime, CancellationToken.None);
        Assert.True(original["success"]?.GetValue<bool>(), original.ToJsonString());
        Assert.Null(await FindLevel(runtime, name));
        try
        {
            var preview = await RunScript(runtime, writer, "preview");
            Assert.True(preview["success"]?.GetValue<bool>(), preview.ToJsonString());
            Assert.False(preview["changes_applied"]!.GetValue<bool>());
            Assert.True(ActiveChanges(preview)["created"]!.GetValue<int>() > 0);
            Assert.Null(await FindLevel(runtime, name));
            Assert.Equal(original["revision"]!.GetValue<long>(), preview["revision"]!.GetValue<long>());

            var plan = preview["plan_id"]!.GetValue<string>();
            var applied = await RunScript(runtime, writer, "apply", plan);
            Assert.True(applied["success"]?.GetValue<bool>(), applied.ToJsonString());
            Assert.True(applied["changes_applied"]!.GetValue<bool>());
            Assert.NotNull(await FindLevel(runtime, name));
            Assert.Equal("PLAN_NOT_FOUND", (await RunScript(runtime, writer, "apply", plan))["code"]?.GetValue<string>());
        }
        finally
        {
            // Only the exact level created by this test may be removed. Never save automatically.
            if (await FindLevel(runtime, name) is not null)
            {
                var remover = InTransaction($$"""Doc.Delete(Elements<Level>().Single(level => level.Name == "{{name}}").Id);""");
                var cleanup = await RunScript(runtime, remover, "preview");
                var deleted = cleanup["success"]?.GetValue<bool>() == true ? await RunScript(runtime, remover, "apply", cleanup["plan_id"]!.GetValue<string>()) : cleanup;
                Assert.True(deleted["success"]?.GetValue<bool>(), "Temporary level cleanup failed: " + deleted.ToJsonString());
            }
        }
    }

    [LiveRevitFact]
    public async Task CodeModeReadsEveryOpenDocumentOfTheSession()
    {
        var runtime = TestRuntime();
        var status = await CodeModeCommands.StatusAsync(runtime, CancellationToken.None);
        Assert.True(status["success"]?.GetValue<bool>(), status.ToJsonString());
        var listed = status["documents"]!.AsArray();
        Assert.Single(listed, d => d!["active"]!.GetValue<bool>() && d["title"]!.GetValue<string>() == runtime.Target.Document);

        var read = await RunScript(runtime, """
            foreach (var d in Docs)
                Out.Row(d.Title, d.Equals(Doc), new FilteredElementCollector(d).WhereElementIsNotElementType().GetElementCount() > 0);
            return DocByTitle(Doc.Title).Equals(Doc) ? Docs.Count : -1;
            """, "read");
        Assert.True(read["success"]?.GetValue<bool>(), read.ToJsonString());
        Assert.Equal(listed.Count, read["return"]!.GetValue<int>());
    }

    /// <summary>DREAMSIGN_REVIT_OPEN_FILE: a saved Dreamsign_MCP_*.rvt that is not open in Revit.</summary>
    [LiveRevitFact("DREAMSIGN_REVIT_OPEN_FILE")]
    public async Task CodeModeOpensAFileReadsItAndClosesItWithoutSaving()
    {
        var file = Environment.GetEnvironmentVariable("DREAMSIGN_REVIT_OPEN_FILE")!;
        Assert.StartsWith(ToolCatalog.TestProjectPrefix, Path.GetFileNameWithoutExtension(file));
        var runtime = TestRuntime();
        var path = JsonSerializer.Serialize(file);
        Assert.False(await IsOpen(runtime, path), "Close the test file in Revit first");

        var read = await RunScript(runtime, $$"""
            var d = Open({{path}});
            return new FilteredElementCollector(d).WhereElementIsNotElementType().GetElementCount();
            """, "read");
        Assert.True(read["success"]?.GetValue<bool>(), read.ToJsonString());
        Assert.True(read["return"]!.GetValue<int>() > 0);
        Assert.False(await IsOpen(runtime, path));

        var writer = $$"""
            var d = Open({{path}});
            using var tx = new Transaction(d, "Dreamsign Code Mode test");
            if (tx.Start() != TransactionStatus.Started)
                throw new InvalidOperationException("Could not start transaction");
            Level.Create(d, M(321.123));
            tx.Commit();
            """;
        var write = await RunScript(runtime, writer, "read");
        Assert.Equal("WRITE_IN_READ_MODE", write["code"]?.GetValue<string>());
        Assert.False(await IsOpen(runtime, path));

        // Documents opened by Open stay read-only in write modes until saving is supported.
        var preview = await RunScript(runtime, writer, "preview");
        Assert.Equal("OPENED_DOCUMENT_CHANGED", preview["code"]?.GetValue<string>());
        Assert.False(preview["changes_applied"]!.GetValue<bool>());
        Assert.False(await IsOpen(runtime, path));
    }

    /// <summary>DREAMSIGN_REVIT_SECOND_DOCUMENT: title of another saved Dreamsign_MCP_* project open in the same Revit session; the active one needs a wall.</summary>
    [LiveRevitFact("DREAMSIGN_REVIT_SECOND_DOCUMENT")]
    public async Task CodeModeCopiesAWallIntoAnotherOpenDocument()
    {
        var second = Environment.GetEnvironmentVariable("DREAMSIGN_REVIT_SECOND_DOCUMENT")!;
        Assert.StartsWith(ToolCatalog.TestProjectPrefix, second);
        var runtime = TestRuntime();
        var title = JsonSerializer.Serialize(second);
        var copy = $$"""
            var target = DocByTitle({{title}});
            var wall = Elements<Wall>().OrderBy(w => w.Id.Value).First();
            using var tx = new Transaction(target, "Dreamsign Code Mode test");
            if (tx.Start() != TransactionStatus.Started)
                throw new InvalidOperationException("Could not start transaction");
            var copied = ElementTransformUtils.CopyElements(Doc, new List<ElementId> { wall.Id }, target, Transform.Identity, new CopyPasteOptions());
            if (tx.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("Could not commit transaction");
            return string.Join(",", copied.Select(id => id.Value));
            """;

        var stale = await RunScript(runtime, copy, "preview");
        var preview = await RunScript(runtime, copy, "preview");
        Assert.True(preview["success"]?.GetValue<bool>(), preview.ToJsonString());
        Assert.False(preview["changes_applied"]!.GetValue<bool>());
        var changed = Assert.Single(preview["changes"]!.AsArray())!;
        Assert.Equal(second, changed["document"]!.GetValue<string>());
        Assert.False(changed["active"]!.GetValue<bool>());
        Assert.True(changed["created"]!.GetValue<int>() >= 1);

        var applied = await RunScript(runtime, copy, "apply", preview["plan_id"]!.GetValue<string>());
        var copied = applied["return"]?.GetValue<string>() ?? "";
        try
        {
            Assert.True(applied["success"]?.GetValue<bool>(), applied.ToJsonString());
            Assert.True(applied["changes_applied"]!.GetValue<bool>());
            Assert.Equal("PLAN_STALE", (await RunScript(runtime, copy, "apply", stale["plan_id"]!.GetValue<string>()))["code"]?.GetValue<string>());
        }
        finally
        {
            // Only the elements copied by this test may be removed. Never save automatically.
            if (copied.Length > 0)
            {
                var remover = $$"""
                    var target = DocByTitle({{title}});
                    using var tx = new Transaction(target, "Dreamsign Code Mode test");
                    if (tx.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("Could not start transaction");
                    target.Delete("{{copied}}".Split(',').Select(id => new ElementId(long.Parse(id))).ToList());
                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Could not commit transaction");
                    """;
                var cleanup = await RunScript(runtime, remover, "preview");
                var deleted = cleanup["success"]?.GetValue<bool>() == true ? await RunScript(runtime, remover, "apply", cleanup["plan_id"]!.GetValue<string>()) : cleanup;
                Assert.True(deleted["success"]?.GetValue<bool>(), "Copied wall cleanup failed: " + deleted.ToJsonString());
            }
        }
    }

    private static JsonNode ActiveChanges(JsonObject result)
        => result["changes"]!.AsArray().Single(d => d!["active"]!.GetValue<bool>())!;

    private static BridgeRuntime TestRuntime()
    {
        var data = Environment.GetEnvironmentVariable("DREAMSIGN_REVIT_TEST_DATA_DIR")
            ?? throw new InvalidOperationException("DREAMSIGN_REVIT_TEST_DATA_DIR must point to a configured test target");
        var store = new StateStore(data);
        Assert.StartsWith(ToolCatalog.TestProjectPrefix, store.Target.Document);
        return new BridgeRuntime(store, new NamedPipeTransport(CodeModeCommands.ClientTimeout));
    }

    private static async Task<bool> IsOpen(BridgeRuntime runtime, string serializedPath)
    {
        var found = await RunScript(runtime, $$"""return Docs.Any(d => string.Equals(d.PathName, {{serializedPath}}, StringComparison.OrdinalIgnoreCase));""", "read");
        Assert.True(found["success"]?.GetValue<bool>(), found.ToJsonString());
        return found["return"]!.GetValue<bool>();
    }

    private static string InTransaction(string body) => $$"""
        using var tx = new Transaction(Doc, "Dreamsign Code Mode test");
        if (tx.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Could not start transaction");
        {{body}}
        if (tx.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Could not commit transaction");
        """;

    private static Task<JsonObject> RunScript(BridgeRuntime runtime, string source, string mode, string? plan = null)
    {
        var arguments = new JsonObject { ["source"] = source, ["mode"] = mode };
        if (plan is not null)
            arguments["plan_id"] = plan;
        return runtime.HandleAsync("run_script", arguments);
    }

    private static async Task<string?> FindLevel(BridgeRuntime runtime, string name)
    {
        var found = await RunScript(runtime, $$"""return Elements<Level>().SingleOrDefault(level => level.Name == "{{name}}")?.UniqueId;""", "read");
        Assert.True(found["success"]?.GetValue<bool>(), found.ToJsonString());
        return found["return"]?.GetValue<string>();
    }
}
