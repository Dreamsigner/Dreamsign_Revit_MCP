---
name: dreamsign-revit-code-mode
description: Read or edit the authorized open Revit 2027 model and the other documents open in its Revit session (for example, copy elements between projects) with a short C# script run by Dreamsign.Revit.Mcp.exe. Preview script writes before applying them from Codex.
---

# Dreamsign Revit Code Mode

The Revit add-in runs a C# script (`.csx`) against the authorized active
document and returns the script output. Filter, loop and aggregate inside the
script. A script can also read and write every document open in the same Revit
session, for example to copy elements from one project to another. It can open
a saved `.rvt` or `.rfa` file in the background, read-only.

Select the active document in the Dreamsign MCP panel. The document must have
an existing Revit file path ending in `.rvt`, `.rfa`, `.rte` or `.rft`. If Revit
creates an unsaved document from a template, save the new document before
selecting it. Use APIs appropriate to the target, such as `Doc.FamilyManager`
in a family document.

Use the Autodesk Revit API directly from a C# script whenever it can satisfy
the request within the authorized scope of Code Mode. Consider Dynamo when the
user explicitly requests it or the task requires a Dynamo graph or a
Dynamo-specific capability.

## Interactive Revit commands

When a step requires the Revit interface, prepare a local automation script
before opening the command. Verify the target document, view and command state
before sending input. Calculate drawing positions from the current view and
window geometry. Wait for an observable ready state with a bounded timeout, then
verify the result through the API. Stop and inspect the model if the outcome is
unknown.

For an authorized task, a preplanned local script and isolated screenshots for
verification or diagnosis need no separate approval. If the only remaining way
to proceed requires steering Revit through successive screenshots, explain why
and wait for the user's explicit approval before starting that workflow.

## Commands

Commands print one line of JSON. Invalid command-line syntax is reported on standard
error. Failures exit non-zero. In PowerShell, run a quoted executable path with the
call operator `& "C:\...\Dreamsign.Revit.Mcp.exe" status`.

| Command | Use |
|---|---|
| `Dreamsign.Revit.Mcp.exe status` | Target document, revision, `document_token`, and `documents` open in the session (title, path, active, family; at most 50). Run first. |
| `Dreamsign.Revit.Mcp.exe run FILE.csx` | Run a script in read mode. Output capped at 8000 characters. |
| `Dreamsign.Revit.Mcp.exe run FILE.csx --max-output N` | Same, cap N (256 to 100000). Raise only when needed. |
| `Dreamsign.Revit.Mcp.exe run FILE.csx --preview` | Simulate a write and roll back its changes in every document. Review `changes` (one entry per changed document) and capture `plan_id`. |
| `Dreamsign.Revit.Mcp.exe run FILE.csx --apply PLAN_ID` | Apply the exact previewed script to the same documents, revisions and active view. |
| `Dreamsign.Revit.Mcp.exe api [WORD]` | Dreamsign helper signatures, optionally filtered. |
| `Dreamsign.Revit.Mcp.exe install-skill` | Install or update this skill for Claude Code and Codex; add `--client Claude` or `--client Codex` for one. |

Result: `{"success":true,"output":[...],"truncated":false,"return":...,"elapsed_ms":..,"warnings":[]}`.
`truncated:true` means later output was dropped: print less, or aggregate.

## Editing from Codex

For an authorized write, run `status` first and verify the target and the other
open documents. In the script, open a `Transaction` on the document you change
(`Doc` or one from `Docs`/`DocByTitle`), dispose it with `using`, and verify that
`Commit()` returns `TransactionStatus.Committed`. Close every transaction before
the script ends, and leave the active document and view unchanged. Use element
IDs and queries for selection. Run with `--preview` and review `changes`. Run the
exact same file with `--apply` and the returned `plan_id` when the preview matches
the requested change. Both commands run without a click or confirmation in Revit.
The plan is valid for five minutes and can be executed once; it becomes stale
(`PLAN_STALE`) if the active document or view changed, or if any document open
in the session was modified, closed or opened since the preview: any change to
an open document between preview and apply requires a new preview. Applying commits the edit in Revit without
saving any file. Keep scripts deterministic and keep external side effects out
of a preview. Write scripts must be self-contained. The compiler rejects `#load` and `#r`.

`changes` lists one object per document with net changes; unchanged documents
are absent:
`{"document":"B","path":"C:\\...\\B.rvt","active":false,"created":1,"modified":0,"deleted":0,"created_ids":[...],"modified_ids":[],"deleted_ids":[]}`.
ID lists hold at most 20 IDs. Apply compares each document with the preview:
same documents, same number of created elements, same modified and deleted IDs.
Revit has no transaction across documents: apply commits the other documents
first, by title then path, then the active one. If one fails after another has
committed, the result is `PARTIAL_APPLY`.

Only element changes (created, modified, deleted) are tracked and compared. A
change without elements, such as document settings or units, is not guaranteed
when the script changes several documents: make it in a separate script that
changes only the active document.

## Script surface

- `Doc` (`Document`), `UiDoc` (`UIDocument`): full Revit API. Namespaces
  `System`, `System.Linq`, `System.Collections.Generic`, `Autodesk.Revit.DB`,
  `Autodesk.Revit.UI` are imported.
- `Docs`: documents open in the Revit session, including `Doc`, without linked
  models. `DocByTitle(title)` returns the one with exactly that title (copy it
  from `status`) and fails if none or several match; then select by `PathName`.
- `Open(path)` returns the open document with that absolute `.rvt`/`.rfa` path,
  or opens the file in the background (a workshared file is detached). The
  host closes it without saving when the script ends, even after an error or
  timeout. Read from it in the same script; never keep its reference. A document
  opened this way is read-only in every mode (`OPENED_DOCUMENT_CHANGED`).
- Units: `M(meters)` to internal, `ToM(length)`, `ToM2(area)` to metres.
- Queries: `Elements<T>()`, `OfCategory(BuiltInCategory)`, `ById(long)`.
- `CreateMassSurface(name, templatePath, outline)` creates and places a loadable conceptual mass with one planar face. Use a unique family name, an absolute path to a conceptual mass `.rft`, and a closed planar `CurveLoop` in project coordinates (Revit internal units). Call it in preview and apply without opening a transaction around it. Read the returned `FamilyInstance.Id` from the apply result.
- Output: `Out.Text(s)`, `Out.Row(a, b, ...)`, `Out.Table(rows, "col", ...)`, `Out.Count("label", n)`.
  A `return` value is added to the result and counts toward the cap.
- `TestName(s)` adds the `Dreamsign_MCP_` prefix.

## Rules

- Print only what answers the question. Never dump whole elements or parameter lists.
- Prefer counts and short tables; round numbers (`Math.Round(x, 3)`).
- Plain `run` is read-only. If a script commits model changes in read mode, the host rolls them back and returns an error.
- `--preview` and `--apply` can write to every document open in the Revit
  interface. Documents opened by `Open` stay read-only. Use `Docs`, `DocByTitle`
  and `Open`, not `Doc.Application.Documents` or `OpenDocumentFile`.
- Never save: `Save`/`SaveAs` are rejected, and the owner saves each project.
- Opening a large file blocks Revit and is not interrupted by the 90 s limit.
- For a loadable mass surface, let `CreateMassSurface` manage its temporary family document and verify the placed face. A template change between preview and apply invalidates the comparison and rolls back the project changes.
- `await` is rejected at compile time: scripts run synchronously on the Revit thread.
- A 90 s limit is checked automatically in every loop, method, local function and lambda block.
- Rejected at compile time (`DS0001`): `TaskDialog`, `Document.Save/SaveAs/Close`,
  `SynchronizeWithCentral`, `ReloadLatest`, `UIDocument.SaveAndClose`,
  `OpenAndActivateDocument`, `OpenDocumentFile` (use `Open`), `PostCommand`, interactive picks and
  placement, `System.Diagnostics.Process`, `Thread.Sleep` and message boxes. This guardrail covers accidental calls.

## Errors

| Code | Meaning and action |
|---|---|
| `COMPILE_ERROR` | `diagnostics` give `(line,col): CSxxxx message` (or `DS0001`/`DS0002` for blocked APIs and `await`). Fix the script; Revit was not touched. |
| `COMPILE_TIMEOUT` | Compilation took over 20 s or another one is still running. Retry once. |
| `DOCUMENT_UNAVAILABLE` | The active document is read-only or busy with a transaction. Ask the owner to finish the Revit command. |
| `WRITE_IN_READ_MODE` | The script changed a document (active, open or opened; other ones in `documents`); changes were undone. Remove the write. |
| `PLAN_NOT_FOUND` / `PLAN_EXPIRED` / `PLAN_STALE` / `SCRIPT_CHANGED` | A document was modified, closed or opened since the preview, or the plan is invalid. Run `status`, verify the documents, then preview the intended script again. |
| `PREVIEW_MISMATCH` | The replay produced different element effects and was rolled back. Inspect the result before preparing a new preview. |
| `PARTIAL_APPLY` | Apply committed some documents only. `documents` gives each `status`: `committed`, `rolled_back` or `unknown` (`outcome_unknown:true`); at most 20, with `documents_total` when longer, and `documents_not_closed` if an `Open` document stayed open. Never re-run the apply: run `status`, inspect each listed document and tell the owner. |
| `OPENED_DOCUMENT_CHANGED` | The script changed a document opened by `Open` (`documents`). Everything was undone; such documents are read-only for now. Write only to documents open in Revit. |
| `FOREIGN_DOCUMENT_CHANGED` | The script changed a document the host could not frame, such as one it created through the API (`NewFamilyDocument`, `EditFamily`). Those changes were NOT undone (`changes_applied:true`); the others were. Tell the owner; list `documents`. |
| `DOCUMENT_NOT_CLOSED` | A document opened by `Open` stayed open, unsaved (`documents`). Tell the owner; never save it. With `changes_applied:true` the apply WAS committed: never run it again. |
| `SCRIPT_ERROR` / `SCRIPT_TIMEOUT` | Script or Revit failure, timeout, or nested group rollback. Check `changes_applied` and fix the script before a new preview. |
| `ROLLBACK_FAILED` | Outcome unknown (`open_transaction:true` if the script left one open). `documents` may give each document's `status` (`unknown` for a group in doubt). Run `status`, inspect, tell the owner. |
| `TIMEOUT_OUTCOME_UNKNOWN` | Revit did not answer in time. Run `status` and re-read; never re-run a write. |
| `TARGET_UNAVAILABLE`, `BRIDGE_UNAVAILABLE` | Check that the authorized document is active in Revit and the add-in is loaded. |
| `UPGRADE_REQUIRED` | The loaded add-in is older than this executable supports. Ask the owner to update the installation and restart Revit. |
| `STATE_ERROR` | Local state problem, or another Code Mode command is still running. Wait for it to finish, then retry once. |
| `INVALID_ARGUMENTS` / `INTERNAL_ERROR` | Fix the command or script file; report `INTERNAL_ERROR` messages to the owner. |

## Example: walls per level

```csharp
var rows = Elements<Wall>()
    .GroupBy(w => Doc.GetElement(w.LevelId)?.Name ?? "(none)")
    .OrderBy(g => g.Key)
    .Select(g => new object[] { g.Key, g.Count() });
Out.Table(rows, "level", "walls");
```

## Example: count walls in another document

```csharp
var other = Open(@"C:\Projects\Reference.rvt"); // or DocByTitle("Reference")
Out.Count("walls", new FilteredElementCollector(other).OfClass(typeof(Wall)).GetElementCount());
```

## Example: copy walls from another open project into the active one

```csharp
class UseDestinationTypes : IDuplicateTypeNamesHandler
{
    public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args)
        => DuplicateTypeAction.UseDestinationTypes; // no dialog for duplicate type names
}

var source = DocByTitle("Project A");
var ids = new FilteredElementCollector(source).OfClass(typeof(Wall)).ToElementIds();
var options = new CopyPasteOptions();
options.SetDuplicateTypeNamesHandler(new UseDestinationTypes());
ICollection<ElementId> copied;
// After a class declaration, use a using block: `using var` does not compile there.
using (var tx = new Transaction(Doc, "Copy walls"))
{
    if (tx.Start() != TransactionStatus.Started)
        throw new InvalidOperationException("Could not start transaction");
    copied = ElementTransformUtils.CopyElements(source, ids, Doc, Transform.Identity, options);
    if (tx.Commit() != TransactionStatus.Committed)
        throw new InvalidOperationException("Could not commit transaction");
}
Out.Count("copied", copied.Count);
```

To write into another document, open the transaction on that document instead
of `Doc`. Select a level or other host by name in the target document when the
copied elements depend on it.

## Example: windows without Mark on a level, in metres

```csharp
var level = Elements<Level>().Single(l => l.Name == "Level 2");
var rows = OfCategory(BuiltInCategory.OST_Windows)
    .OfType<FamilyInstance>()
    .Where(w => w.LevelId == level.Id
        && string.IsNullOrWhiteSpace(w.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString()))
    .Select(w => new object[]
    {
        w.Id.Value,
        w.Symbol.Name,
        Math.Round(ToM(w.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM)?.AsDouble() ?? 0), 3)
    });
Out.Table(rows, "id", "type", "sill_m");
```
