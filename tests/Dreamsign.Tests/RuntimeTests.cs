using System.Text.Json.Nodes;
using Dreamsign.Contracts;
using Dreamsign.Server;
using Xunit;

namespace Dreamsign.Tests;

public sealed class RuntimeTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "Dreamsign.Tests", Guid.NewGuid().ToString("N"));
    private static readonly BridgeTarget Target = new("ExampleProject", @"C:\Projects\ExampleProject.rvt");
    private StateStore Store()
    {
        var store = new StateStore(directory);
        store.Configure(Target);
        return store;
    }
    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, true);
    }

    [Fact]
    public async Task StaleConfiguredPidIsReplacedByDiscoveredPid()
    {
        var fake = new FakeTransport((op, a, t) => Task.FromResult(new JsonObject { ["success"] = t.Pid == 7, ["document"] = Target.Document, ["path"] = Target.Path, ["bridge_version"] = "0.3.0" }), [7]);
        var result = await TargetResolver.ResolveAsync(Target with
        {
            Pid = 99
        }, fake);
        Assert.True(result["success"]!.GetValue<bool>());
        Assert.Equal(7, result["pid"]!.GetValue<int>());
    }

    [Fact]
    public async Task AmbiguityAndWrongPathsNeverExecuteWrites()
    {
        var fake = new FakeTransport((op, a, t) => Task.FromResult(new JsonObject { ["success"] = true, ["document"] = Target.Document, ["path"] = Target.Path, ["bridge_version"] = ToolCatalog.Version }), [7, 8]);
        var runtime = new BridgeRuntime(Store(), fake);
        var result = await runtime.HandleAsync("run_script", Script("preview"));
        Assert.Equal("AMBIGUOUS_TARGET", result["code"]!.GetValue<string>());
        Assert.All(fake.Calls, call => Assert.Equal("get_active_document", call.Operation));
        var wrong = new FakeTransport((op, a, t) => Task.FromResult(new JsonObject { ["success"] = true, ["document"] = Target.Document, ["path"] = @"C:\Other\ExampleProject.rvt" }), [7]);
        Assert.Equal("TARGET_UNAVAILABLE", (await TargetResolver.ResolveAsync(Target, wrong))["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task UnknownOperationsAndInvalidArgumentsAreRejectedBeforeDiscovery()
    {
        var fake = new FakeTransport((op, a, t) => throw new Exception("Must not reach transport"), [7]);
        var runtime = new BridgeRuntime(Store(), fake);
        await Assert.ThrowsAsync<ArgumentException>(() => runtime.HandleAsync("save_project", new() { ["document_token"] = "t" }));
        await Assert.ThrowsAsync<ArgumentException>(() => runtime.HandleAsync("run_script", new() { ["source"] = "1", ["mode"] = "read", ["max_output"] = 100001 }));
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task TimeoutIsReturnedWithoutRetry()
    {
        var fake = Successful((op, a) => ToolCatalog.Error("TIMEOUT_OUTCOME_UNKNOWN", "Inspect before retry"));
        var arguments = Script("apply");
        arguments["plan_id"] = "p";
        var result = await new BridgeRuntime(Store(), fake).HandleAsync("run_script", arguments);
        Assert.Equal("TIMEOUT_OUTCOME_UNKNOWN", result["code"]!.GetValue<string>());
        Assert.Single(fake.Calls, c => c.Operation == "run_script");
    }

    [Theory]
    [InlineData("0.8.0")]
    [InlineData("0.7.0")]
    [InlineData("0.6.0")]
    [InlineData("0.5.0")]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData(null)]
    public async Task OlderOrUnknownBridgeCannotRunScripts(string? version)
    {
        var fake = new FakeTransport((op, a, t) => Task.FromResult(new JsonObject { ["success"] = true, ["document"] = Target.Document, ["path"] = Target.Path, ["bridge_version"] = version }), [7]);
        var result = await new BridgeRuntime(Store(), fake).HandleAsync("run_script", Script("read"));
        Assert.Equal("UPGRADE_REQUIRED", result["code"]!.GetValue<string>());
        Assert.Equal($"run_script requires the Dreamsign Revit add-in {ToolCatalog.MinimumBridgeVersion} or later; the loaded add-in reports {(string.IsNullOrEmpty(version) ? "no version" : version)}. Update the installation, then restart Revit.", result["message"]!.GetValue<string>());
        Assert.All(fake.Calls, c => Assert.Equal("get_active_document", c.Operation));
    }

    [Theory]
    [InlineData("0.9.0")]
    [InlineData("0.10.1")]
    [InlineData("1.0.0")]
    public async Task CurrentOrNewerBridgeRunsScripts(string version)
    {
        var fake = new FakeTransport((op, a, t) => Task.FromResult(op == "get_active_document"
            ? new JsonObject { ["success"] = true, ["document"] = Target.Document, ["path"] = Target.Path, ["bridge_version"] = version }
            : new JsonObject { ["success"] = true }), [7]);
        var result = await new BridgeRuntime(Store(), fake).HandleAsync("run_script", Script("read"));
        Assert.True(result["success"]!.GetValue<bool>());
        Assert.Single(fake.Calls, c => c.Operation == "run_script");
    }

    [Fact]
    public async Task StatusReportsAnOlderBridgeWithoutRejectingIt()
    {
        var fake = new FakeTransport((op, a, t) => Task.FromResult(new JsonObject { ["success"] = true, ["document"] = Target.Document, ["path"] = Target.Path, ["bridge_version"] = "0.6.0" }), [7]);
        var result = await new BridgeRuntime(Store(), fake).HandleAsync("get_active_document", new());
        Assert.Equal("0.6.0", result["bridge_version"]!.GetValue<string>());
    }

    private static JsonObject Script(string mode) => new() { ["source"] = "return 1;", ["mode"] = mode };

    private static FakeTransport Successful(Func<string, JsonObject, JsonObject> result) => new((op, a, t) => Task.FromResult(op == "get_active_document"
        ? new JsonObject { ["success"] = true, ["document"] = Target.Document, ["path"] = Target.Path, ["bridge_version"] = ToolCatalog.Version }
        : result(op, a)), [7]);
}

internal sealed class FakeTransport(Func<string, JsonObject, BridgeTarget, Task<JsonObject>> send, IReadOnlyList<int> pids) : IBridgeTransport
{
    public List<(string Operation, JsonObject Arguments, BridgeTarget Target)> Calls { get; } = [];
    public IReadOnlyList<int> EnumeratePids() => pids;
    public Task<JsonObject> SendAsync(string operation, JsonObject arguments, BridgeTarget target, CancellationToken cancellationToken = default)
    {
        Calls.Add((operation, (JsonObject)arguments.DeepClone(), target));
        return send(operation, arguments, target);
    }
}
