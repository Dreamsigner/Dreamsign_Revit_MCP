using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Dreamsign.Contracts;
using Dreamsign.Scripting;

namespace AstraRevitBridge
{
    /// <summary>
    /// Compiles Code Mode scripts on the pipe thread and runs them on the Revit thread.
    /// Roslyn types stay behind this class so a missing scripting assembly only affects run_script.
    /// </summary>
    static class ScriptHost
    {
        /// <summary>Pipe deadline before compilation: compile budget, then the Revit wait, plus a margin.</summary>
        internal const int PipeDeadlineBeforeCompileMs = (ToolCatalog.ScriptCompileBudgetSeconds + ToolCatalog.ScriptWaitSeconds + ToolCatalog.ScriptPipeMarginSeconds) * 1000;
        /// <summary>Pipe deadline re-armed once compiled: the Revit wait plus a margin to write the response.</summary>
        internal const int PipeDeadlineAfterCompileMs = (ToolCatalog.ScriptWaitSeconds + ToolCatalog.ScriptPipeMarginSeconds) * 1000;
        internal const int WaitMs = ToolCatalog.ScriptWaitSeconds * 1000;
        static readonly TimeSpan CompileBudget = TimeSpan.FromSeconds(ToolCatalog.ScriptCompileBudgetSeconds), ExecutionBudget = TimeSpan.FromSeconds(ToolCatalog.ScriptExecutionSeconds);
        /// <summary>APIs that would show UI, save, close, open or start processes. A guardrail against accidents, not a security sandbox.</summary>
        static readonly string[] DeniedSymbols =
        {
            "Autodesk.Revit.UI.TaskDialog",
            "Autodesk.Revit.DB.Document.Save",
            "Autodesk.Revit.DB.Document.SaveAs",
            "Autodesk.Revit.DB.Document.Close",
            "Autodesk.Revit.UI.UIDocument.SaveAndClose",
            "Autodesk.Revit.UI.UIApplication.OpenAndActivateDocument",
            "Autodesk.Revit.UI.UIApplication.PostCommand",
            "Autodesk.Revit.ApplicationServices.Application.OpenDocumentFile",
            "System.Diagnostics.Process"
        };
        const int MaxWarnings = 20, MaxForeignDocuments = 20;
        static readonly object CompilerGate = new object();
        static ScriptCompiler compiler;

        static ScriptCompiler Compiler
        {
            get
            {
                lock (CompilerGate)
                    return compiler ?? (compiler = new ScriptCompiler(
                        new[] { typeof(Document).Assembly.Location, typeof(UIDocument).Assembly.Location, typeof(ScriptOutput).Assembly.Location, typeof(RevitScriptGlobals).Assembly.Location },
                        new[] { "Autodesk.Revit.DB", "Autodesk.Revit.UI", "Dreamsign.Scripting" },
                        DeniedSymbols, rejectAwait: true));
            }
        }

        /// <summary>Compiles the script of a run_script request into <paramref name="job"/>. Returns a failure to send back, or null when the job may be raised.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsonObject Prepare(JsonObject arguments, Job job)
        {
            try
            {
                job.Script = Compiler.Compile(arguments["source"]?.GetValue<string>() ?? "", typeof(RevitScriptGlobals), CompileBudget);
                return null;
            }
            catch (ScriptCompileException e)
            {
                return ScriptResult.Failure("COMPILE_ERROR", "Script compilation failed; Revit was not touched", e.Diagnostics);
            }
            catch (TimeoutException e)
            {
                return ScriptResult.Failure("COMPILE_TIMEOUT", e.Message + "; Revit was not touched");
            }
        }

        /// <summary>Runs a compiled script in read mode: inside a transaction group that is always rolled back, with no Revit dialog.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsonObject RunRead(UIApplication ui, Document doc, object compiled, JsonObject arguments)
        {
            var script = compiled as CompiledScript ?? throw new InvalidOperationException("Script was not compiled before execution");
            var output = new ScriptOutput(arguments["max_output"]?.GetValue<int>() ?? ToolCatalog.ScriptMaxOutputDefault);
            var monitor = new ChangeMonitor(doc);
            var app = ui.Application;
            app.DocumentChanged += monitor.OnDocumentChanged;
            app.FailuresProcessing += monitor.OnFailuresProcessing;
            var previousContext = SynchronizationContext.Current;
            var watch = Stopwatch.StartNew();
            JsonObject result;
            try
            {
                // Scripts must not await: without a context a continuation cannot deadlock the Revit thread.
                SynchronizationContext.SetSynchronizationContext(null);
                var globals = new RevitScriptGlobals(ui.ActiveUIDocument, output);
                var outcome = RunGuarded(doc, script, globals);
                result = monitor.Foreign.Count > 0 ? ForeignFailure(monitor)
                    : monitor.TargetChanged ? WithOutput(ScriptResult.Failure("WRITE_IN_READ_MODE", "The script modified the model in read mode; its changes were undone"), output)
                    : outcome.Awaited ? WithOutput(ScriptResult.Failure("SCRIPT_ERROR", AwaitMessage), output)
                    : outcome.Error == null ? ScriptResult.Success(output, outcome.Value, watch.ElapsedMilliseconds)
                    : outcome.Error is ScriptTimeoutException ? WithOutput(ScriptResult.Failure("SCRIPT_TIMEOUT", outcome.Error.Message + "; the read guard was rolled back"), output)
                    : WithOutput(ScriptResult.Failure("SCRIPT_ERROR", IsWrongThread(outcome.Error) ? AwaitMessage : outcome.Error.GetType().Name + ": " + outcome.Error.Message), output);
                if (result["success"]?.GetValue<bool>() != true && monitor.Foreign.Count == 0)
                    result["changes_applied"] = false;
                if (outcome.OpenTransaction)
                    result["open_transaction"] = true;
            }
            catch (RollbackFailedException e)
            {
                result = ScriptResult.Failure("ROLLBACK_FAILED", "Read guard could not be rolled back (" + e.Message + "). Inspect the model before any further action");
                result["outcome_unknown"] = true;
                if (e.OpenTransaction)
                    result["open_transaction"] = true;
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
                app.DocumentChanged -= monitor.OnDocumentChanged;
                app.FailuresProcessing -= monitor.OnFailuresProcessing;
            }
            result["warnings"] = new JsonArray(monitor.Warnings.Select(w => (JsonNode)w).ToArray());
            result["elapsed_ms"] ??= watch.ElapsedMilliseconds;
            return result;
        }

        const string AwaitMessage = "await is not supported in scripts: they run synchronously on the Revit thread";

        /// <summary>Revit API calls from a thread-pool continuation fail with an "API context" message.</summary>
        static bool IsWrongThread(Exception e)
            => e.Message.IndexOf("API context", StringComparison.OrdinalIgnoreCase) >= 0
            || e.Message.IndexOf("outside of Revit API", StringComparison.OrdinalIgnoreCase) >= 0;

        sealed class Outcome
        {
            public object Value; public Exception Error; public bool Awaited, OpenTransaction;
        }

        sealed class RollbackFailedException : Exception
        {
            public RollbackFailedException(Exception inner, bool openTransaction) : base(inner.Message, inner)
            {
                OpenTransaction = openTransaction;
            }

            public bool OpenTransaction
            {
                get;
            }
        }

        static Outcome RunGuarded(Document doc, CompiledScript script, RevitScriptGlobals globals)
        {
            var outcome = new Outcome();
            // A read-only document cannot start a transaction, so it cannot be written either.
            var group = doc.IsReadOnly ? null : new TransactionGroup(doc, "Dreamsign script (read)");
            try
            {
                if (group != null && group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Cannot open the read guard transaction group");
                using (ScriptDeadline.Start(ExecutionBudget))
                {
                    var run = script.RunAsync(globals, CancellationToken.None);
                    // A script that awaited has continued off the Revit thread; wait for it, then report the misuse.
                    outcome.Awaited = !run.IsCompleted;
                    outcome.Value = run.GetAwaiter().GetResult();
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                outcome.Error = e;
            }
            finally
            {
                // A transaction the script left open cannot be closed without its object; it is reported.
                outcome.OpenTransaction = doc.IsModifiable;
                if (group != null)
                {
                    try
                    {
                        if (group.HasStarted() && !group.HasEnded())
                            group.RollBack();
                    }
                    catch (Exception e) { throw new RollbackFailedException(e, outcome.OpenTransaction); }
                    finally { group.Dispose(); }
                }
            }
            return outcome;
        }

        static JsonObject WithOutput(JsonObject failure, ScriptOutput output)
        {
            failure["output"] = output.Lines.DeepClone();
            failure["truncated"] = output.Truncated;
            return failure;
        }

        static JsonObject ForeignFailure(ChangeMonitor monitor)
        {
            var failure = ScriptResult.Failure("FOREIGN_DOCUMENT_CHANGED", "The script changed another open document. Those changes were NOT undone; inspect the listed documents");
            failure["documents"] = new JsonArray(monitor.Foreign.Take(MaxForeignDocuments).Select(t => (JsonNode)t).ToArray());
            failure["changes_applied"] = true;
            return failure;
        }

        sealed class ChangeMonitor
        {
            readonly Document target;
            public bool TargetChanged;
            public readonly List<string> Foreign = new List<string>();
            public readonly List<string> Warnings = new List<string>();

            public ChangeMonitor(Document target)
            {
                this.target = target;
            }

            public void OnDocumentChanged(object sender, DocumentChangedEventArgs e)
            {
                var changed = e.GetDocument();
                if (changed.Equals(target))
                    TargetChanged = true;
                else if (!Foreign.Contains(changed.Title))
                    Foreign.Add(changed.Title);
            }

            /// <summary>Warnings are deleted and reported; errors roll back. Revit never shows a dialog for them.</summary>
            public void OnFailuresProcessing(object sender, FailuresProcessingEventArgs e)
            {
                var accessor = e.GetFailuresAccessor();
                var messages = accessor.GetFailureMessages();
                if (messages.Count == 0)
                    return;
                var hasError = false;
                foreach (var message in messages)
                {
                    var warning = message.GetSeverity() == FailureSeverity.Warning;
                    if (Warnings.Count < MaxWarnings)
                        Warnings.Add((warning ? "" : "error: ") + message.GetDescriptionText());
                    if (warning)
                        accessor.DeleteWarning(message);
                    else
                        hasError = true;
                }
                if (!hasError)
                {
                    e.SetProcessingResult(FailureProcessingResult.Continue);
                    return;
                }
                var options = accessor.GetFailureHandlingOptions();
                options.SetClearAfterRollback(true);
                accessor.SetFailureHandlingOptions(options);
                e.SetProcessingResult(FailureProcessingResult.ProceedWithRollBack);
            }
        }
    }
}
