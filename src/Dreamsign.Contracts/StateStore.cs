using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dreamsign.Contracts;

namespace Dreamsign.Contracts;

public sealed class StateStore(string directory)
{
    public string DirectoryPath { get; } = Path.GetFullPath(directory);
    public string StatePath => Path.Combine(DirectoryPath, "project-state.json");
    public FileStream AcquireLease()
    {
        Directory.CreateDirectory(DirectoryPath);
        // Fail before dispatch if another process is operating on the same local state.
        return new FileStream(Path.Combine(DirectoryPath, ".operation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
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
        var state = File.Exists(StatePath) ? Read() : NewDocumentState(target);
        // Mapping and baseline belong to one exact target and cannot migrate to a different model.
        var changedDocument = !BridgeTarget.FromJson(state["target"]!.AsObject()).MatchesDocument(target);
        if (changedDocument || state["multi_document"] is not null)
            Backup();
        if (changedDocument)
        {
            state["mapping"] = new JsonObject();
            state["baseline"] = new JsonObject { ["live"] = false, ["counts"] = new JsonObject() };
            state.Remove("last_operation");
            state.Remove("mapping_status");
        }
        state.Remove("multi_document");
        state["target"] = target.ToJson();
        Save(state);
    }

    public void SelectMultipleDocuments(IReadOnlyList<BridgeTarget> targets)
    {
        if (targets.Count < 2)
            throw new ArgumentException("Sélectionnez au moins deux documents enregistrés.");
        var pid = targets[0].Pid;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = targets.Select(target =>
        {
            target.Validate();
            if (pid is null || target.Pid != pid || !IsSupportedDocumentPath(target.Path)
                || !paths.Add(Path.GetFullPath(target.Path)))
                throw new ArgumentException("Sélectionnez des fichiers Revit distincts ouverts dans la même fenêtre.");
            return target with
            {
                Path = Path.GetFullPath(target.Path)
            };
        }).ToArray();

        using var lease = AcquireLease();
        var state = File.Exists(StatePath) ? Read() : NewDocumentState(normalized[0]);
        var primary = BridgeTarget.FromJson(state["target"]!.AsObject());
        var previous = state["multi_document"]?.AsArray();
        var documents = new JsonArray();
        foreach (var target in normalized)
        {
            var entry = previous?.OfType<JsonObject>()
                .FirstOrDefault(item => target.MatchesDocument(BridgeTarget.FromJson(item["target"]!.AsObject())))
                ?.DeepClone().AsObject() ?? NewDocumentState(target);
            entry["target"] = target.ToJson();
            // Reuse the primary document's existing state while it is authorized in this mode.
            documents.Add(primary.MatchesDocument(target) ? new JsonObject { ["target"] = target.ToJson() } : entry);
        }
        Backup();
        state["multi_document"] = documents;
        Save(state);
    }

    public static BridgeTarget[] MultipleDocuments(JsonObject state) =>
        state["multi_document"]?.AsArray().Select(entry => BridgeTarget.FromJson(entry!["target"]!.AsObject())).ToArray() ?? [];

    public static JsonObject DocumentState(JsonObject state, BridgeTarget target)
    {
        if (target.MatchesDocument(BridgeTarget.FromJson(state["target"]!.AsObject())))
            return state;
        return state["multi_document"]!.AsArray().OfType<JsonObject>()
            .Single(entry => target.MatchesDocument(BridgeTarget.FromJson(entry["target"]!.AsObject())));
    }

    private static JsonObject NewDocumentState(BridgeTarget target) => new()
    {
        ["version"] = 1,
        ["target"] = target.ToJson(),
        ["decisions"] = new JsonObject { ["units"] = "meters" },
        ["open_items"] = new JsonArray(),
        ["baseline"] = new JsonObject { ["live"] = false, ["counts"] = new JsonObject() },
        ["mapping"] = new JsonObject()
    };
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
    public string Record(string operation, JsonObject result, BridgeTarget? target = null)
    {
        var id = Guid.TryParse(result["request_id"]?.ToString(), out var parsed) ? parsed : Guid.NewGuid();
        var reports = Path.Combine(DirectoryPath, "reports");
        Directory.CreateDirectory(reports);
        var path = Path.Combine(reports, id.ToString("D") + ".json");
        File.WriteAllText(path, new JsonObject { ["utc"] = DateTime.UtcNow.ToString("o"), ["operation"] = operation, ["result"] = result.DeepClone() }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var root = Read();
        var state = target is null ? root : DocumentState(root, target);
        state["last_operation"] = new JsonObject { ["utc"] = DateTime.UtcNow.ToString("o"), ["operation"] = operation, ["success"] = result["success"]?.DeepClone(), ["request_id"] = result["request_id"]?.DeepClone(), ["detail_report"] = path };
        var mapping = state["mapping"]?.AsObject() ?? new JsonObject();
        if (state["mapping"] is null)
            state["mapping"] = mapping;
        if (result["rolled_back"]?.GetValue<bool>() != true && result["status"]?.ToString() != "preview")
        {
            foreach (var row in result["results"]?.AsArray() ?? [])
            {
                if (row?["success"]?.GetValue<bool>() != true)
                    continue;
                if (row["source_id"] is JsonNode source && row["unique_id"] is JsonNode uid)
                    mapping[source.ToString()] = new JsonObject { ["unique_id"] = uid.DeepClone(), ["kind"] = row["class"]?.DeepClone() };
                if (row["status"]?.ToString() == "deleted")
                    foreach (var key in mapping.Where(p => p.Value?["unique_id"]?.ToString() == row["identifier"]?.ToString()).Select(p => p.Key).ToArray())
                        mapping.Remove(key);
            }
            if (result["success"]?.GetValue<bool>() == true && operation == "run_workflow")
                state["mapping_status"] = "refresh_required_after_category_delete";
        }
        Save(root);
        return path;
    }
}
