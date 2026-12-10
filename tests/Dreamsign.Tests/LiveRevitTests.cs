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
        Assert.True(preview["changes"]!["created"]!.GetValue<int>() > 0);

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
        var transport = new NamedPipeTransport(CodeModeCommands.ClientTimeout);
        var runtime = new BridgeRuntime(store, transport);
        var name = ToolCatalog.TestProjectPrefix + Guid.NewGuid().ToString("N");
        var writer = $$"""
            using var tx = new Transaction(Doc, "Dreamsign Code Mode test");
            if (tx.Start() != TransactionStatus.Started)
                throw new InvalidOperationException("Could not start transaction");
            var level = Level.Create(Doc, M(321.123));
            level.Name = "{{name}}";
            if (tx.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("Could not commit transaction");
            """;
        var reader = $$"""return Elements<Level>().SingleOrDefault(level => level.Name == "{{name}}")?.UniqueId;""";

        Task<JsonObject> Run(string source, string mode, string? plan = null)
        {
            var arguments = new JsonObject { ["source"] = source, ["mode"] = mode };
            if (plan is not null)
                arguments["plan_id"] = plan;
            return runtime.HandleAsync("run_script", arguments);
        }

        async Task<string?> FindLevel()
        {
            var found = await Run(reader, "read");
            Assert.True(found["success"]?.GetValue<bool>(), found.ToJsonString());
            return found["return"]?.GetValue<string>();
        }

        var original = await CodeModeCommands.StatusAsync(runtime, CancellationToken.None);
        Assert.True(original["success"]?.GetValue<bool>(), original.ToJsonString());
        Assert.Null(await FindLevel());
        try
        {
            var preview = await Run(writer, "preview");
            Assert.True(preview["success"]?.GetValue<bool>(), preview.ToJsonString());
            Assert.False(preview["changes_applied"]!.GetValue<bool>());
            Assert.True(preview["changes"]!["created"]!.GetValue<int>() > 0);
            Assert.Null(await FindLevel());
            Assert.Equal(original["revision"]!.GetValue<long>(), preview["revision"]!.GetValue<long>());

            var plan = preview["plan_id"]!.GetValue<string>();
            var applied = await Run(writer, "apply", plan);
            Assert.True(applied["success"]?.GetValue<bool>(), applied.ToJsonString());
            Assert.True(applied["changes_applied"]!.GetValue<bool>());
            Assert.NotNull(await FindLevel());
            Assert.Equal("PLAN_NOT_FOUND", (await Run(writer, "apply", plan))["code"]?.GetValue<string>());
        }
        finally
        {
            // Only the exact level created by this test may be removed. Never save automatically.
            if (await FindLevel() is not null)
            {
                var remover = $$"""
                    using var tx = new Transaction(Doc, "Dreamsign Code Mode test cleanup");
                    if (tx.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("Could not start transaction");
                    Doc.Delete(Elements<Level>().Single(level => level.Name == "{{name}}").Id);
                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Could not commit transaction");
                    """;
                var cleanup = await Run(remover, "preview");
                var deleted = cleanup["success"]?.GetValue<bool>() == true ? await Run(remover, "apply", cleanup["plan_id"]!.GetValue<string>()) : cleanup;
                Assert.True(deleted["success"]?.GetValue<bool>(), "Temporary level cleanup failed: " + deleted.ToJsonString());
            }
        }
    }
}
