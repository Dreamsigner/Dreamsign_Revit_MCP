using System.Text.Json.Nodes;
using Dreamsign.Contracts;

namespace Dreamsign.Server;

public sealed class BridgeRuntime(StateStore store, IBridgeTransport transport)
{
    /// <summary>The configured target; throws <see cref="InvalidOperationException"/> when none is configured.</summary>
    public BridgeTarget Target => store.Target;
    private readonly SemaphoreSlim gate = new(1, 1);
    public async Task<JsonObject> HandleAsync(string operation, JsonObject arguments, CancellationToken cancellationToken = default)
    {
        SchemaValidator.Validate(arguments, ToolCatalog.Get(operation).Schema);
        await gate.WaitAsync(cancellationToken);
        try
        {
            using var lease = store.AcquireLease();
            return await HandleCoreAsync(operation, arguments, cancellationToken);
        }
        finally { gate.Release(); }
    }

    private async Task<JsonObject> HandleCoreAsync(string operation, JsonObject arguments, CancellationToken cancellationToken)
    {
        var target = store.Target;
        var found = await TargetResolver.ResolveAsync(target, transport, cancellationToken);
        if (found["success"]?.GetValue<bool>() != true)
            return found;
        return await transport.SendAsync(operation, (JsonObject)arguments.DeepClone(), target with
        {
            Pid = found["pid"]!.GetValue<int>()
        }, cancellationToken);
    }
}
