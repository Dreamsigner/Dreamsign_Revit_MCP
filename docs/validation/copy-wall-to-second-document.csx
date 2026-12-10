// Native check of multi-document writes (0.9.0, phase 2): copies the first wall of the
// active test project (A) into a second test project (B) open in the same Revit session.
// Replace the title below with the exact title of B, as listed by `status`.
// Run with --preview, then --apply PLAN_ID. Never run it on a real project.
class UseDestinationTypes : IDuplicateTypeNamesHandler
{
    public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args)
        => DuplicateTypeAction.UseDestinationTypes;
}

var target = DocByTitle("Dreamsign_MCP_B");
if (!target.Title.StartsWith("Dreamsign_MCP_", StringComparison.Ordinal) || !Doc.Title.StartsWith("Dreamsign_MCP_", StringComparison.Ordinal))
    throw new InvalidOperationException("Both documents must be Dreamsign_MCP_ test projects");

var wall = Elements<Wall>().OrderBy(w => w.Id.Value).First();
var options = new CopyPasteOptions();
options.SetDuplicateTypeNamesHandler(new UseDestinationTypes());
// A block, not `using var`: after a class declaration the script parser reads `using var` as a directive.
ICollection<ElementId> copied;
using (var tx = new Transaction(target, "Dreamsign_MCP_ copy wall"))
{
    if (tx.Start() != TransactionStatus.Started)
        throw new InvalidOperationException("Could not start transaction");
    copied = ElementTransformUtils.CopyElements(Doc, new List<ElementId> { wall.Id }, target, Transform.Identity, options);
    if (tx.Commit() != TransactionStatus.Committed)
        throw new InvalidOperationException("Could not commit transaction");
}
Out.Row("source wall", wall.Id.Value);
Out.Row("copied", string.Join(",", copied.Select(id => id.Value)));
