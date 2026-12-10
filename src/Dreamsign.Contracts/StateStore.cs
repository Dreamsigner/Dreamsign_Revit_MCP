using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dreamsign.Contracts;

namespace Dreamsign.Contracts;

public sealed class StateStore(string directory)
{
    public string DirectoryPath { get; } = Path.GetFullPath(directory);
    public string StatePath => Path.Combine(DirectoryPath, "project-state.json");
    /// <summary>How long a command waits for another operation on the same state directory before giving up.</summary>
    public static TimeSpan LeaseWait { get; } = TimeSpan.FromSeconds(5);
    public const string OperationInProgressMessage = "Another Code Mode operation is in progress for this state directory; retry when it has finished.";
    private const int LeaseRetryMilliseconds = 100;

    public FileStream AcquireLease() => AcquireLease(LeaseWait);

    /// <summary>Excludes other processes using the same local state; waits at most <paramref name="wait"/> for a running operation to finish.</summary>
    public FileStream AcquireLease(TimeSpan wait)
    {
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, ".operation.lock");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException e) when (IsSharingViolation(e))
            {
                if (watch.Elapsed >= wait)
                    throw new InvalidOperationException(OperationInProgressMessage, e);
                Thread.Sleep(LeaseRetryMilliseconds);
            }
        }
    }

    // ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION.
    private static bool IsSharingViolation(IOException e) => (e.HResult & 0xFFFF) is 32 or 33;
    public JsonObject Read()
    {
        if (!File.Exists(StatePath))
            throw new InvalidOperationException("Configure a target first: Dreamsign.Revit.Mcp configure --document TITLE --path ABSOLUTE_REVIT_PATH");
        return JsonNode.Parse(File.ReadAllText(StatePath))!.AsObject();
    }
    public BridgeTarget Target => BridgeTarget.FromJson(Read()["target"]!.AsObject());
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".rvt", ".rfa", ".rte", ".rft"
    };
    public static bool IsSupportedDocumentPath(string path) =>
        Path.IsPathFullyQualified(path) && DocumentExtensions.Contains(Path.GetExtension(path)) && File.Exists(path);

    public BridgeTarget SelectDocument(string document, string path, int? pid = null)
    {
        if (!IsSupportedDocumentPath(path))
            throw new ArgumentException("Sélectionnez un fichier Revit existant (.rvt, .rfa, .rte ou .rft) avec un chemin absolu.");
        var target = new BridgeTarget(document, Path.GetFullPath(path), pid);
        using var lease = AcquireLease();
        Configure(target);
        return target;
    }
    public void Configure(BridgeTarget target)
    {
        target.Validate();
        var state = File.Exists(StatePath) ? Read() : new JsonObject
        {
            ["version"] = 1,
            ["decisions"] = new JsonObject { ["units"] = "meters" },
            ["open_items"] = new JsonArray(),
            ["baseline"] = new JsonObject { ["live"] = false, ["counts"] = new JsonObject() },
            ["mapping"] = new JsonObject()
        };
        // Mapping and baseline belong to one exact target and cannot migrate to a different model.
        if (state["target"]?["document"]?.ToString() != target.Document ||
            !string.Equals(state["target"]?["path"]?.ToString(), target.Path, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(StatePath))
                Backup();
            state["mapping"] = new JsonObject();
            state["baseline"] = new JsonObject { ["live"] = false, ["counts"] = new JsonObject() };
            state.Remove("last_operation");
        }
        state["target"] = target.ToJson();
        Save(state);
    }
    public void Backup()
    {
        if (File.Exists(StatePath))
            File.Copy(StatePath, Path.Combine(DirectoryPath, "project-state.before-" + Guid.NewGuid().ToString("N") + ".json"));
    }
    public void Save(JsonObject state)
    {
        Directory.CreateDirectory(DirectoryPath);
        var temp = StatePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, state.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(temp, StatePath, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
