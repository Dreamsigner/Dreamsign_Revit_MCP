# Dreamsign Code Mode — Phase 1 (lecture) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `Dreamsign.Revit.Mcp.exe run script.csx` runs a C# script inside Revit, in read mode, and prints a capped, single-line JSON result.

**Architecture:** New project `Dreamsign.Scripting` (Roslyn, no Revit, no Contracts) compiles scripts and caps output; it is unit-tested offline. Server gets CLI commands `run`, `status` and `api`, which send a new pipe operation `run_script`. That operation is never exposed through MCP profiles. The add-in compiles the script on the pipe thread, then runs it on the Revit thread inside a `TransactionGroup` that is always rolled back.

**Tech Stack:** C# / .NET 10, `Microsoft.CodeAnalysis.CSharp.Scripting`, xUnit, Revit 2027 API.

**Spec:** `docs/superpowers/specs/2026-11-28-dreamsign-code-mode-design.md`

Phase 2 (separate plan) covers `--preview`, `--apply`, `call` and the Revit status indicator. Phase 1 ends with the owner's token measurement.

## Global Constraints

- Contracts must not depend on Server, Desktop, Scripting, Roslyn or Autodesk.
- Server must not reference `Dreamsign.Scripting` or any `Microsoft.CodeAnalysis*` package.
- Revit API calls only inside the add-in's `ExternalEvent` handler.
- Restore with `--locked-mode`; any lock-file update is intentional and listed in the final report.
- Pipe limits unchanged: request ≤ 262144 bytes, response ≤ 1048576 bytes.
- Existing 24 operations keep their timeouts (25 s expiry, 30 s add-in wait, 35 s client).
- `run_script` timeouts: client 120 s, add-in execution 90 s, compile budget 20 s.
- Default output cap 8000 characters; `--max-output` accepted range 256–100000.
- No dialog or warning is ever shown in Revit; warnings and errors return in the JSON output.
- Test names in English; user docs in French; generated test names use `Dreamsign_MCP_`.
- Do not start, close or restart Revit; do not install the add-in; do not run native tests.
- Do not commit; leave changes in the working tree on branch `feature/code-mode`.

## Review Focus

1. Script with a compile error: JSON `{success:false, code:"COMPILE_ERROR", diagnostics:[...]}` with line numbers, Revit never touched. Test in Task 2.
2. Script printing more than the cap: output cut at the cap, `truncated:true`, never a pipe `RESPONSE_TOO_LARGE`. Test in Task 2.
3. Script file missing, empty, or over 200 KiB: clear `INVALID_ARGUMENTS` before any pipe call. Test in Task 3.
4. Revit not running or target not configured: `run` exits non-zero with the existing `BRIDGE_UNAVAILABLE` / target error, not a stack trace. Test in Task 3.
5. `run_script` requested through the MCP `serve --profile full`: absent from the tool list. Test in Task 1.

---

### Task 1: Catalogue entry for `run_script`, hidden from MCP

**Files:**
- Modify: `src/Dreamsign.Contracts/tool-catalog.json` (append one entry)
- Modify: `src/Dreamsign.Contracts/ToolCatalog.cs`
- Test: `tests/Dreamsign.Tests/ContractTests.cs`

**Interfaces:**
- Produces: `ToolCatalog.CodeModeOperations : IReadOnlyList<string>` = Base operations + `"run_script"`; `ToolCatalog.ScriptMaxOutputDefault = 8000`; `ToolCatalog.ScriptSourceBytes = 204800`. `ToolCatalog.ForProfile(any)` never returns `run_script`. `ToolCatalog.Commands` includes it, so the add-in accepts it.

Schema of `run_script`: `source` string required, `minLength` 1, `maxLength` 204800; `mode` string enum `["read"]` required; `max_output` integer 256–100000 optional. `additionalProperties: false`, `readOnlyHint: true`. The phase 2 plan widens `mode`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void RunScriptIsNeverExposedThroughMcpProfiles()
{
    foreach (var p in new[] { "inspection", "workflow", "modeling", "diagnostic", "full" })
        Assert.DoesNotContain(ToolCatalog.ForProfile(p), t => t.Name == "run_script");
    Assert.Contains("run_script", ToolCatalog.Commands);
    Assert.Contains("run_script", ToolCatalog.CodeModeOperations);
}
[Fact] public void RunScriptSchemaRejectsUnknownModeAndOversizedOutput()
{
    var schema = ToolCatalog.Get("run_script").Schema;
    SchemaValidator.Validate(new JsonObject { ["source"] = "1", ["mode"] = "read" }, schema);
    Assert.Throws<ArgumentException>(() => SchemaValidator.Validate(new JsonObject { ["source"] = "1", ["mode"] = "apply" }, schema));
    Assert.Throws<ArgumentException>(() => SchemaValidator.Validate(new JsonObject { ["source"] = "1", ["mode"] = "read", ["max_output"] = 100001 }, schema));
}
```

- [ ] **Step 2:** Run `dotnet test tests/Dreamsign.Tests -c Release --filter "FullyQualifiedName~ContractTests"`. Expected: FAIL (unknown tool `run_script`).
- [ ] **Step 3:** Add the catalogue entry and the members above. `ForProfile("full")` returns `All` minus internal names (`run_script`).
- [ ] **Step 4:** Re-run. Expected: PASS. Fix any existing test that counted 24 tools by asserting on profiles, not on `All.Count`.

### Task 2: `Dreamsign.Scripting` — compile, cache, cap

**Files:**
- Create: `src/Dreamsign.Scripting/Dreamsign.Scripting.csproj` (net10.0, `PackageReference Microsoft.CodeAnalysis.CSharp.Scripting`, latest stable compatible with .NET 10; no project references)
- Create: `src/Dreamsign.Scripting/ScriptCompiler.cs`, `ScriptOutput.cs`, `ScriptResult.cs`
- Modify: `Dreamsign.Revit.MCP.sln`, `tests/Dreamsign.Tests/Dreamsign.Tests.csproj` (reference Scripting), `tests/Dreamsign.Tests/ArchitectureTests.cs`
- Test: `tests/Dreamsign.Tests/ScriptingTests.cs`

**Interfaces:**
- Produces:
  - `sealed class ScriptCompiler(IEnumerable<string> referencePaths, IEnumerable<string> imports)`
    - `CompiledScript Compile(string source, Type globalsType, TimeSpan budget)`: throws `ScriptCompileException` (with `IReadOnlyList<string> Diagnostics`, formatted `"(line,col): CSxxxx message"`, at most 20) on errors, or `TimeoutException` past budget. Cache key: SHA-256 hex of source + globals type full name; bounded to 32 entries.
    - `static string Hash(string source)`: lowercase SHA-256 hex.
  - `sealed class CompiledScript { string Hash; Task<object?> RunAsync(object globals, CancellationToken ct); }`
  - `sealed class ScriptOutput(int maxChars)`: `void Text(string)`, `void Row(params object?[] values)`, `void Table(IEnumerable<object?[]> rows, params string[] headers)`, `void Count(string label, int n)`; `JsonArray Lines`; `bool Truncated`; `int Length`. Each call appends one JSON value; when the next value would exceed `maxChars`, it is dropped and `Truncated` becomes true.
  - `static JsonObject ScriptResult.Success(ScriptOutput o, object? returnValue, long elapsedMs)` → `{success:true, output:[...], truncated, return, elapsed_ms}`; `return` is serialized by `System.Text.Json`, or `ToString()` if serialization fails, and counts toward the cap.
  - `static JsonObject ScriptResult.Failure(string code, string message, IReadOnlyList<string>? diagnostics = null)`.
- Default imports: `System`, `System.Linq`, `System.Collections.Generic`.

- [ ] **Step 1: Write the failing tests** (globals type `public sealed class TestGlobals { public ScriptOutput Out { get; init; } = new(8000); public int Answer => 42; }`)

```csharp
[Fact] public async Task CompiledScriptReadsGlobalsAndReturnsValue()  // "Out.Row(Answer); return Answer + 1;" → Lines == [[42]], return 43
[Fact] public void CompileErrorReportsLineNumbers()                   // "int x = ;" → ScriptCompileException, Diagnostics[0] starts with "(1,"
[Fact] public void SameSourceIsCompiledOnce()                         // two Compile calls return the same CompiledScript instance
[Fact] public void OutputStopsAtCapAndFlagsTruncation()               // cap 256, 100 Row("abcdefghij") → Length <= 256, Truncated true
[Fact] public void ResultSerializesReturnValueWithinCap()             // Success(...) JSON string length <= cap + 200
[Fact] public void CompileOverBudgetThrowsTimeout()                   // budget TimeSpan.Zero → TimeoutException
```

Add to `ArchitectureTests`: `[InlineData("Dreamsign.Scripting", "")]`, and a test that `Dreamsign.Server.csproj` and `Dreamsign.Contracts.csproj` contain no `PackageReference` starting with `Microsoft.CodeAnalysis`.

- [ ] **Step 2:** Run `--filter "FullyQualifiedName~ScriptingTests|FullyQualifiedName~ArchitectureTests"`. Expected: FAIL (types missing).
- [ ] **Step 3:** Implement. Use `CSharpScript.Create<object>(source, ScriptOptions.Default.WithReferences(...).WithImports(...), globalsType)`, then `Compile()`, then `CreateDelegate()`. Run compilation under `Task.Run` with the budget.
- [ ] **Step 4:** Re-run. Expected: PASS. Run `dotnet restore tests/Dreamsign.Tests/Dreamsign.Tests.csproj` once without `--locked-mode` to add the new package to the lock files, and report the lock-file diff.

### Task 3: Server CLI `run`, `status`, `api`

**Files:**
- Modify: `src/Dreamsign.Server/CommandOptions.cs`, `Commands.cs`, `Program.cs` (help text), `BridgeRuntime.cs`
- Create: `src/Dreamsign.Server/CodeModeCommands.cs`
- Create: `src/Dreamsign.Contracts/code-mode-api.txt` (embedded resource) — one helper signature per line, as listed in Task 4
- Test: `tests/Dreamsign.Tests/CodeModeCommandTests.cs`

**Interfaces:**
- Consumes: `ToolCatalog.CodeModeOperations`, `ToolCatalog.ScriptSourceBytes`, `ToolCatalog.ScriptMaxOutputDefault` (Task 1).
- Produces:
  - `BridgeRuntime(StateStore store, IBridgeTransport transport, IReadOnlyCollection<string> operations)`: new overload; the existing profile constructor delegates to it.
  - `static Task<(JsonObject Result, int ExitCode)> CodeModeCommands.RunAsync(string scriptPath, int maxOutput, BridgeRuntime runtime, CancellationToken ct)`.
  - `static JsonObject CodeModeCommands.Status(...)` wraps `get_active_document` and returns `{success, document, path, revision, document_token, bridge_version}` or the error unchanged.
  - `static string CodeModeCommands.Api(string? filter)`: lines of `code-mode-api.txt` containing `filter` (case-insensitive), or all lines.
- CLI: `run FILE [--max-output N] [--data-dir DIR]`, `status [--data-dir DIR]`, `api [WORD]`. Output: `result.ToJsonString()` on one line (no indentation) for these three commands. Exit code 0 on success, 1 on `success:false`.
- `run` uses `new NamedPipeTransport(TimeSpan.FromSeconds(120))`; other commands keep the default.

- [ ] **Step 1: Write the failing tests** (fake `IBridgeTransport` recording the operation and arguments; `get_active_document` / discovery replies stubbed the way `RuntimeTests` already does)

```csharp
[Fact] public async Task RunSendsScriptSourceInReadMode()         // operation "run_script", arguments source == file text, mode == "read", max_output == 8000
[Fact] public async Task RunRejectsMissingEmptyOrOversizedFile()  // missing, "", 204801 bytes → code INVALID_ARGUMENTS, transport never called
[Fact] public void RunRejectsMaxOutputOutsideRange()              // CommandOptions.Parse(["run","a.csx","--max-output","255"]) throws ArgumentException
[Fact] public async Task RunPropagatesBridgeUnavailableWithExitCodeOne()
[Fact] public void ApiFiltersHelperSignatures()                   // Api("ToM") lines all contain "ToM"; Api(null) == all lines
[Fact] public void RunOutputIsSingleLineJson()                    // serialized result contains no '\n'
```

- [ ] **Step 2:** Run `--filter "FullyQualifiedName~CodeModeCommandTests"`. Expected: FAIL.
- [ ] **Step 3:** Implement. `CommandOptions` accepts the positional FILE / WORD argument for `run` / `api` only, and `max-output` only for `run`.
- [ ] **Step 4:** Re-run, then the whole suite. Expected: PASS.

### Task 4: Add-in — execute `run_script` in read mode

**Files:**
- Create: `src/Dreamsign.Revit/ScriptHost.cs`, `src/Dreamsign.Revit/RevitScriptGlobals.cs`
- Modify: `src/Dreamsign.Revit/Bridge.cs` (per-operation timeouts, pre-compile, dispatch), `src/Dreamsign.Revit/Dreamsign.Revit.csproj` (reference Scripting), `src/Dreamsign.Server/Dreamsign.Server.csproj` (`StageRevitAddin` copies `Dreamsign.Scripting.dll` and every `Microsoft.CodeAnalysis*.dll` plus their dependencies from the add-in output), `tests/Dreamsign.Tests/ArchitectureTests.cs` (Revit allowed refs: `Dreamsign.Contracts,Dreamsign.Desktop,Dreamsign.Scripting`)

**Interfaces:**
- Consumes: `ScriptCompiler`, `CompiledScript`, `ScriptOutput`, `ScriptResult` (Task 2).
- Produces: `public sealed class RevitScriptGlobals` with `Document Doc`, `UIDocument UiDoc`, `ScriptOutput Out`, `double M(double meters)`, `double ToM(double internalLength)`, `double ToM2(double internalArea)`, `IEnumerable<T> Elements<T>() where T : Element`, `IEnumerable<Element> OfCategory(BuiltInCategory c)`, `Element ById(long id)`, `string TestName(string s)` (prefixes `Dreamsign_MCP_`). Each helper calls `CheckDeadline()`, which throws `ScriptTimeoutException` after 90 s. The lines of `code-mode-api.txt` are exactly these signatures.

Behaviour, in this order:
1. In `Serve`, for `run_script` only: compile on the pipe thread with references `RevitAPI.dll`, `RevitAPIUI.dll` (from `typeof(Document).Assembly.Location`), `Dreamsign.Scripting.dll` and the runtime's `System.*`, with imports adding `Autodesk.Revit.DB`, `Autodesk.Revit.UI` and `Dreamsign.Scripting`. Budget 20 s. A compile error returns `ScriptResult.Failure("COMPILE_ERROR", …, diagnostics)` without raising the event.
2. Wait for the job up to 110 s instead of 30 s; pipe deadline 125 s instead of 45 s, for `run_script` only. Job expiry before start stays 25 s.
3. On the Revit thread, run `ScriptHost.RunRead(ui, doc, compiled, maxOutput)`:
   - subscribe to `Application.DocumentChanged` and `Application.FailuresProcessing`;
   - open `TransactionGroup(doc, "Dreamsign script (read)")` and run `compiled.RunAsync(globals).GetAwaiter().GetResult()`;
   - always `RollBack()` the group;
   - any change on `doc` → `Failure("WRITE_IN_READ_MODE", …)`, changes undone;
   - any change on another document → `Failure("FOREIGN_DOCUMENT_CHANGED", …)` listing document titles;
   - in `FailuresProcessing`, delete warnings and record their text, roll back on errors (`ProceedWithRollBack`), and never let a dialog show;
   - add `warnings: [...]` (max 20) to the result;
   - `ScriptTimeoutException` → `Failure("SCRIPT_TIMEOUT", …)` with `changes_applied:false`; other exceptions → `Failure("SCRIPT_ERROR", message ≤ 400 chars)`;
   - always unsubscribe in `finally`.
4. The expected-document checks in `Dispatch` apply to `run_script` unchanged.

- [ ] **Step 1:** Run `dotnet build src/Dreamsign.Revit -c Release` (needs local Revit 2027 DLLs, no Revit process). Expected: build succeeds before changes (baseline).
- [ ] **Step 2:** Implement the files above.
- [ ] **Step 3:** Run `dotnet build src/Dreamsign.Revit -c Release -p:TreatWarningsAsErrors=true`. Expected: success, and `Dreamsign.Scripting.dll` plus `Microsoft.CodeAnalysis*.dll` present in `bin/Release/net10.0-windows`.
- [ ] **Step 4:** Run the full offline suite (architecture tests updated). Expected: PASS.

### Task 5: Assistant guide and documentation

**Files:**
- Create: `skills/dreamsign-code-mode/SKILL.md` (English; frontmatter `name: dreamsign-code-mode`, description triggering on Revit work; target ≤ 1500 tokens)
- Modify: `docs/README.md` (link the spec and this plan as current design work), `CHANGELOG.md` (Unreleased: Code Mode read mode), `docs/DEVELOPMENT.md` (how to build and stage the add-in with Scripting)

SKILL.md content, in this order: the commands (`status`, `run FILE`, `run FILE --max-output N`, `api [WORD]`); the rule to print only what is needed and filter inside the script; the error codes and what to do (`TIMEOUT_OUTCOME_UNKNOWN` → `status` and re-read, never re-run a write; `WRITE_IN_READ_MODE`; `COMPILE_ERROR`); never touch `Doc.Application.Documents`; two examples (count walls per level; windows without Mark on a level, in metres).

- [ ] **Step 1:** Write the files.
- [ ] **Step 2:** Run the full suite (DocumentationTests checks links). Expected: PASS. Run the whitespace check from CONTRIBUTING.md. Expected: no changes.

### After Task 5 (owner, not the implementer)

Native verification needs the owner's explicit authorization: stage and install the add-in, open a `Dreamsign_MCP_` test model, run the two SKILL examples, and check the risk: Roslyn loads inside Revit 2027. Then the token measurement decides on phase 2.
