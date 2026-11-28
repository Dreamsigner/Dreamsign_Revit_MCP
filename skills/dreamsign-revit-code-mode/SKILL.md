---
name: dreamsign-revit-code-mode
description: Read a Revit 2027 model through Dreamsign Revit Code Mode by writing a short C# script and running it with Dreamsign.Revit.Mcp.exe. Use for any question about the open Revit project (counts, schedules, elements without a value, levels, dimensions) instead of MCP tool calls.
---

# Dreamsign Revit Code Mode (read)

You write a C# script (`.csx`), the Revit add-in runs it inside Revit against the
authorized project, and only what the script prints comes back. Filter, loop and
aggregate inside the script, not in the conversation.

## Commands

All commands print one line of JSON and exit non-zero on failure. In PowerShell, run a
quoted executable path with the call operator: `& "C:\...\Dreamsign.Revit.Mcp.exe" status`.

| Command | Use |
|---|---|
| `Dreamsign.Revit.Mcp.exe status` | Target document, revision, `document_token`. Run first. |
| `Dreamsign.Revit.Mcp.exe run FILE.csx` | Run a script in read mode. Output capped at 8000 characters. |
| `Dreamsign.Revit.Mcp.exe run FILE.csx --max-output N` | Same, cap N (256 to 100000). Raise only when needed. |
| `Dreamsign.Revit.Mcp.exe api [WORD]` | Dreamsign helper signatures, optionally filtered. |
| `Dreamsign.Revit.Mcp.exe install-skill` | Install or update this skill for Claude Code and Codex; add `--client Claude` or `--client Codex` for one. |

Result: `{"success":true,"output":[...],"truncated":false,"return":...,"elapsed_ms":..,"warnings":[]}`.
`truncated:true` means later output was dropped: print less, or aggregate.

## Script surface

- `Doc` (`Document`), `UiDoc` (`UIDocument`): full Revit API. Namespaces
  `System`, `System.Linq`, `System.Collections.Generic`, `Autodesk.Revit.DB`,
  `Autodesk.Revit.UI` are imported.
- Units: `M(meters)` to internal, `ToM(length)`, `ToM2(area)` to metres.
- Queries: `Elements<T>()`, `OfCategory(BuiltInCategory)`, `ById(long)`.
- Output: `Out.Text(s)`, `Out.Row(a, b, ...)`, `Out.Table(rows, "col", ...)`, `Out.Count("label", n)`.
  A `return` value is added to the result and counts toward the cap.
- `TestName(s)` adds the `Dreamsign_MCP_` prefix.

## Rules

- Print only what answers the question. Never dump whole elements or parameter lists.
- Prefer counts and short tables; round numbers (`Math.Round(x, 3)`).
- Read mode only: any model change is undone and the run fails.
- Never touch `Doc.Application.Documents` or another open document.
- `await` is rejected at compile time: scripts run synchronously on the Revit thread.
- A 90 s limit is checked automatically in every loop, method, local function and lambda block.
- Rejected at compile time (`DS0001`): `TaskDialog`, `Document.Save/SaveAs/Close`,
  `UIDocument.SaveAndClose`, `OpenAndActivateDocument`, `OpenDocumentFile`, `PostCommand`,
  `System.Diagnostics.Process`. This is a guardrail against accidents, not a security sandbox.

## Errors

| Code | Meaning and action |
|---|---|
| `COMPILE_ERROR` | `diagnostics` give `(line,col): CSxxxx message` (or `DS0001`/`DS0002` for blocked APIs and `await`). Fix the script; Revit was not touched. |
| `COMPILE_TIMEOUT` | Compilation took over 20 s or another one is still running. Retry once. |
| `WRITE_IN_READ_MODE` | The script changed the model; changes were undone. Remove the write. |
| `FOREIGN_DOCUMENT_CHANGED` | Another document was changed and NOT undone. Tell the owner; list `documents`. |
| `SCRIPT_ERROR` / `SCRIPT_TIMEOUT` | Exception or 90 s limit; nothing changed. Narrow the query. |
| `ROLLBACK_FAILED` | Outcome unknown (`open_transaction:true` if the script left one open). Run `status`, inspect, tell the owner. |
| `TIMEOUT_OUTCOME_UNKNOWN` | Revit did not answer in time. Run `status` and re-read; never re-run a write. |
| `TARGET_UNAVAILABLE`, `BRIDGE_UNAVAILABLE` | Revit or the project is not open. Ask the owner. |

## Example: walls per level

```csharp
var rows = Elements<Wall>()
    .GroupBy(w => Doc.GetElement(w.LevelId)?.Name ?? "(none)")
    .OrderBy(g => g.Key)
    .Select(g => new object[] { g.Key, g.Count() });
Out.Table(rows, "level", "walls");
```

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
