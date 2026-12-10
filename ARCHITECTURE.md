# Architecture

Dreamsign Revit Code Mode has two processes: a short-lived command-line process
started by the assistant, and an add-in hosted by Revit. They communicate through
a local named pipe; the add-in runs every Revit API call on the Revit thread.

```text
assistant --runs--> Dreamsign.Revit.Mcp.exe --named pipe--> Revit add-in --ExternalEvent--> Revit API
                     (Server project)                         |
                     Contracts <------------------------------+--- Desktop (WPF panel)
```

There is no long-running server and no MCP endpoint. Each command starts, sends
at most a few requests, prints one JSON result and exits.

## Components

| Project | Responsibility | Project dependencies |
|---|---|---|
| `src/Dreamsign.Contracts` | Operation schemas, bounded schema validation, target identity, local state, skill installation | None |
| `src/Dreamsign.Server` | Command line (`Dreamsign.Revit.Mcp.exe`): parsing, target discovery, pipe client, installation | Contracts |
| `src/Dreamsign.Desktop` | WPF panel: document selection, skill installation, diagnostics | Contracts |
| `src/Dreamsign.Scripting` | Roslyn compilation, deny list, cooperative deadline, plans and capped JSON output; no Revit dependency | None (Roslyn package) |
| `src/Dreamsign.Revit` | Pipe endpoint, Revit thread dispatch, script execution in transaction groups, `CreateMassSurface` | Contracts, Desktop, Scripting; local Autodesk API |
| `installer/Guard` | MSI action that waits for Revit sessions to exit | No project dependency; links the shared theme |
| `tests/Dreamsign.Tests` | Offline tests and opt-in native tests | Server, Desktop, Scripting; links guard sources |

Server, Contracts and the add-in use .NET 10. Desktop targets Windows/WPF.
The MSI guard targets .NET Framework 4.8 because it is hosted by WiX DTF.

## Bridge operations

The pipe protocol has two operations, defined in `tool-catalog.json`:

- `get_active_document`: identity, path, revision and session token of the
  active document, and up to 50 open documents of the session. Used for target
  discovery, `status` and `doctor`.
- `run_script`: compile and run a C# script in `read`, `preview` or `apply` mode.

## Request path

1. `CommandOptions` parses the command; syntax errors go to standard error
   (exit code 2). Any later failure is a one-line JSON error (exit code 1).
2. `BridgeRuntime` validates the arguments against the operation schema and
   acquires the local-state lease, waiting up to five seconds for another command.
3. `TargetResolver` asks each Revit process exposing the pipe for its active
   document and matches the saved title and full path. Multiple matches are
   rejected; selecting another Revit tab does not authorize it.
4. `run_script` is refused with `UPGRADE_REQUIRED` unless the add-in reports at
   least `ToolCatalog.MinimumBridgeVersion`.
5. `NamedPipeTransport` sends the request with a unique ID and the expected target.
6. The add-in validates the request again. A script is compiled on the pipe
   thread, so a compile error never reaches Revit. The job is then queued and an
   `ExternalEvent` raised. The handler checks the active document and runs the
   operation on the Revit thread. A job not started when the add-in stops waiting
   is refused, so it cannot run after the client was told the outcome is unknown.
7. The client checks the response identity and prints it.

Requests are limited to 256 KiB and responses to 1 MiB. Script timing is set in
`ToolCatalog`: 20 s to compile, 90 s cooperative execution limit, 110 s wait for
the Revit thread and 150 s client timeout. No request is replayed after a timeout.

## Script execution

- Every script runs inside a transaction group. `read` and `preview` always roll
  it back; a model change in `read` mode fails with `WRITE_IN_READ_MODE`.
- `preview` records created, modified and deleted elements per document and
  returns a plan bound to the script hash, the active document token, revision
  and view, and the set of documents open in the session with their revisions.
  Plans expire after five minutes and can be applied once.
- `apply` replays the same script, compares its effects with the plan document by
  document, and assimilates the groups only if they all match: other documents
  first, by title then path, then the active one. A failure after a first commit is
  reported as `PARTIAL_APPLY`.
- Scripts read every open document of the session (`Docs`, `DocByTitle`) and can
  open a `.rvt`/`.rfa` file in the background (`Open`). `ScriptDocumentScope`
  wraps every other editable document in a transaction group, rolled back unless
  an apply assimilates it, and closes script-opened documents without saving,
  even after an error or timeout. Script-opened documents are read-only
  (`OPENED_DOCUMENT_CHANGED` in preview and apply). A document the host could not
  frame keeps the unrecoverable `FOREIGN_DOCUMENT_CHANGED` report. Revit warnings
  are returned, never shown.
- `ScriptPolicy.DeniedSymbols` rejects at compile time APIs that show UI, save,
  close or open documents, start processes or block the thread. `await` is rejected.

## State and installation

- Each user has a state directory under `%LOCALAPPDATA%\DreamsignRevitMCP`
  (`--data-dir` or `DREAMSIGN_MCP_DATA_DIR` override it). It holds the selected
  target, bridge logs, manifest backups and, after a per-user `install`, a copy
  of the add-in. State replacement is atomic.
- The EXE bundles a machine-wide MSI. Shared binaries live under Program Files;
  the target and logs remain per user. The installer does not configure
  assistants or traverse other users' profiles.
- The historical `AstraRevitBridge-2027-` pipe prefix, add-in identifiers, MSI
  upgrade code and executable name are retained for compatibility. Generated
  test names use `Dreamsign_MCP_`. Autodesk DLLs are referenced locally and are
  not distributed.

See [installation](docs/MACHINE-INSTALLATION.md), [security](SECURITY.md) and
[release verification](docs/RELEASING.md) for the operational boundaries.
