using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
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
                        ScriptPolicy.DeniedSymbols, rejectAwait: true));
            }
        }

        /// <summary>Compiles the script of a run_script request into <paramref name="job"/>. Returns a failure to send back, or null when the job may be raised.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsonObject Prepare(JsonObject arguments, Job job)
        {
            try
            {
                var writing = arguments["mode"]?.GetValue<string>() != "read";
                job.Script = Compiler.Compile(arguments["source"].GetValue<string>(), typeof(RevitScriptGlobals), CompileBudget, requireStandalone: writing);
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

        static readonly ScriptPlanStore Plans = new ScriptPlanStore();

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsonObject Run(UIApplication ui, Document doc, object compiled, JsonObject arguments, string token, long revision, Action changed)
        {
            var mode = arguments["mode"]?.GetValue<string>() ?? "read";
            var writing = mode != "read";
            if (writing && (doc.IsReadOnly || doc.IsModifiable))
                return ScriptResult.Failure("DOCUMENT_UNAVAILABLE", "The document is unavailable for a script transaction");
            var script = compiled as CompiledScript ?? throw new InvalidOperationException("Script was not compiled before execution");
            var context = new ScriptPlanContext(token, revision, ui.ActiveUIDocument.ActiveView.Id.Value);
            ScriptPlan plan = null;
            if (mode == "apply")
            {
                var error = Plans.Consume(arguments["plan_id"].GetValue<string>(), script.Hash, context, out plan);
                if (error != null)
                    return ScriptResult.Failure(error, "The script plan is invalid, expired, already used, or no longer matches the document");
            }
            var output = new ScriptOutput(arguments["max_output"]?.GetValue<int>() ?? ToolCatalog.ScriptMaxOutputDefault);
            var app = ui.Application;
            var monitor = new ChangeMonitor(doc, new ScriptDocumentScope(app, doc));
            app.DocumentChanged += monitor.OnDocumentChanged;
            app.FailuresProcessing += monitor.OnFailuresProcessing;
            var previousContext = SynchronizationContext.Current;
            var watch = Stopwatch.StartNew();
            JsonObject result;
            try
            {
                SynchronizationContext.SetSynchronizationContext(null);
                var globals = new RevitScriptGlobals(ui.ActiveUIDocument, output, monitor.Documents, writing ? MassSurfaceFactory(doc, monitor) : null);
                var outcome = RunGuarded(doc, script, globals, mode, monitor, plan, ui, context.ViewId);
                if (outcome.Committed)
                    changed();
                result = Classify(outcome, monitor, output, mode);
                if (result["success"]?.GetValue<bool>() == true && mode == "preview")
                    AddPlan(result, Plans.Create(script.Hash, context, monitor.Changes), token, revision);
                AddEffects(result, outcome, monitor, writing);
            }
            catch (RollbackFailedException e)
            {
                changed();
                result = RollbackFailure(e, monitor);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
                app.DocumentChanged -= monitor.OnDocumentChanged;
                app.FailuresProcessing -= monitor.OnFailuresProcessing;
            }
            result["warnings"] = new JsonArray(monitor.Warnings.Select(w => (JsonNode)w).ToArray());
            result["elapsed_ms"] = watch.ElapsedMilliseconds;
            return result;
        }

        /// <summary>The CreateMassSurface helper of write modes: records the template hash so apply can detect a changed template.</summary>
        static Func<string, string, CurveLoop, FamilyInstance> MassSurfaceFactory(Document doc, ChangeMonitor monitor)
        {
            return (name, templatePath, outline) =>
            {
                if (!Path.IsPathFullyQualified(templatePath) ||
                    !string.Equals(Path.GetExtension(templatePath), ".rft", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("An absolute conceptual mass template (.rft) path is required", nameof(templatePath));

                using var template = File.OpenRead(templatePath);
                monitor.Changes.RecordInput(Convert.ToHexString(SHA256.HashData(template)));
                template.Position = 0;
                ScriptDeadline.Check();
                return ConceptualMassSurface.Create(doc, name, template, outline, monitor.TemporaryDocuments.Add);
            };
        }

        /// <summary>Maps a guarded run to its result; the first matching failure wins.</summary>
        static JsonObject Classify(Outcome outcome, ChangeMonitor monitor, ScriptOutput output, string mode)
        {
            var writing = mode != "read";
            return monitor.Foreign.Count > 0 ? ForeignFailure(monitor)
                : monitor.Documents.NotClosed.Count > 0 ? NotClosedFailure(monitor.Documents.NotClosed, output)
                : writing && monitor.Others.Count > 0 ? OtherDocumentFailure(monitor)
                : outcome.Mismatch ? WithOutput(ScriptResult.Failure("PREVIEW_MISMATCH", "The script effects differ from the preview; changes were undone"), output)
                : mode == "read" && (monitor.TargetChanged || monitor.Others.Count > 0) ? WithOutput(ReadModeFailure(monitor), output)
                : outcome.Awaited ? WithOutput(ScriptResult.Failure("SCRIPT_ERROR", AwaitMessage), output)
                : monitor.Failed ? WithOutput(ScriptResult.Failure("SCRIPT_ERROR", "A Revit transaction failed and was rolled back"), output)
                : writing && monitor.NestedRollback ? WithOutput(ScriptResult.Failure("SCRIPT_ERROR", "A nested group was rolled back; Revit cannot report its element effects reliably"), output)
                : outcome.Error == null ? outcome.Result
                : outcome.Error is ScriptTimeoutException ? WithOutput(ScriptResult.Failure("SCRIPT_TIMEOUT", outcome.Error.Message + "; changes were undone"), output)
                : WithOutput(ScriptResult.Failure("SCRIPT_ERROR", IsWrongThread(outcome.Error) ? AwaitMessage : outcome.Error.GetType().Name + ": " + outcome.Error.Message), output);
        }

        static void AddPlan(JsonObject result, ScriptPlan created, string token, long revision)
        {
            result["plan_id"] = created.Id;
            result["expires_utc"] = created.ExpiresUtc.ToString("o");
            result["document_token"] = token;
            result["revision"] = revision;
        }

        static void AddEffects(JsonObject result, Outcome outcome, ChangeMonitor monitor, bool writing)
        {
            if (writing || result["success"]?.GetValue<bool>() != true)
                result["changes_applied"] = outcome.Committed || monitor.Foreign.Count > 0;
            if (writing && !monitor.NestedRollback)
                result["changes"] = monitor.Changes.Summary();
            if (outcome.OpenTransaction)
                result["open_transaction"] = true;
        }

        static JsonObject RollbackFailure(RollbackFailedException e, ChangeMonitor monitor)
        {
            var result = ScriptResult.Failure("ROLLBACK_FAILED", "Transaction group outcome is unknown (" + e.Message + "). Inspect the model before any further action");
            result["outcome_unknown"] = true;
            if (monitor.Foreign.Count > 0)
                result["documents"] = new JsonArray(monitor.Foreign.Take(MaxForeignDocuments).Select(t => (JsonNode)t).ToArray());
            if (monitor.Documents.NotClosed.Count > 0)
                result["documents_not_closed"] = Titles(monitor.Documents.NotClosed);
            if (e.OpenTransaction)
                result["open_transaction"] = true;
            return result;
        }

        const string AwaitMessage = "await is not supported in scripts: they run synchronously on the Revit thread";

        /// <summary>Revit API calls from a thread-pool continuation fail with an "API context" message.</summary>
        static bool IsWrongThread(Exception e)
            => e.Message.IndexOf("API context", StringComparison.OrdinalIgnoreCase) >= 0
            || e.Message.IndexOf("outside of Revit API", StringComparison.OrdinalIgnoreCase) >= 0;

        sealed class Outcome
        {
            public JsonObject Result;
            public Exception Error;
            public bool Awaited, OpenTransaction, Committed, Mismatch;
        }

        sealed class RollbackFailedException : Exception
        {
            public RollbackFailedException(Exception inner, bool openTransaction) : base(inner.Message, inner) { OpenTransaction = openTransaction; }
            public bool OpenTransaction
            {
                get;
            }
        }

        static Outcome RunGuarded(Document doc, CompiledScript script, RevitScriptGlobals globals, string mode, ChangeMonitor monitor, ScriptPlan plan, UIApplication ui, long viewId)
        {
            var outcome = new Outcome();
            var group = doc.IsReadOnly ? null : new TransactionGroup(doc, "Dreamsign script");
            try
            {
                if (group != null && group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Cannot open script transaction group");
                monitor.Documents.GuardOthers();
                Execute(script, globals, outcome);
                if (mode == "read")
                    return outcome;
                CheckWriteContext(doc, ui, viewId);
                if (mode == "apply" && !outcome.Awaited && !monitor.Failed && !monitor.NestedRollback && monitor.Foreign.Count == 0 && monitor.Others.Count == 0)
                {
                    outcome.Mismatch = !plan.Changes.Matches(monitor.Changes);
                    if (outcome.Mismatch)
                        return outcome;
                    monitor.Collect = false;
                    if (group.Assimilate() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Transaction group assimilation did not commit");
                    outcome.Committed = true;
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { outcome.Error = e; }
            finally
            {
                outcome.OpenTransaction = doc.IsValidObject && doc.IsModifiable;
                monitor.Collect = false;
                try
                {
                    if (group != null)
                        CloseGroup(group, outcome);
                }
                finally { ReleaseDocuments(monitor.Documents, outcome); }
            }
            return outcome;
        }

        /// <summary>Runs the script under the cooperative deadline and serializes its result while the deadline still applies.</summary>
        static void Execute(CompiledScript script, RevitScriptGlobals globals, Outcome outcome)
        {
            using (ScriptDeadline.Start(ExecutionBudget))
            {
                var run = script.RunAsync(globals, CancellationToken.None);
                outcome.Awaited = !run.IsCompleted;
                var value = run.GetAwaiter().GetResult();
                // Returned enumerables and property getters can execute script code during serialization.
                if (!outcome.Awaited)
                    outcome.Result = ScriptResult.Success(globals.Out, value, 0);
                ScriptDeadline.Check();
            }
        }

        /// <summary>A write must end on the same document and view, with every transaction closed.</summary>
        static void CheckWriteContext(Document doc, UIApplication ui, long viewId)
        {
            if (!doc.IsValidObject || !doc.Equals(ui.ActiveUIDocument?.Document))
                throw new InvalidOperationException("Active document changed during script execution");
            if (ui.ActiveUIDocument.ActiveView.Id.Value != viewId)
                throw new InvalidOperationException("Active view changed during script execution");
            if (doc.IsModifiable)
                throw new InvalidOperationException("The script left a transaction open");
        }

        /// <summary>Rolls back the group unless it was assimilated; any doubt about the outcome raises <see cref="RollbackFailedException"/>.</summary>
        static void CloseGroup(TransactionGroup group, Outcome outcome)
        {
            try
            {
                try
                {
                    if (group.HasStarted() && !group.HasEnded() && group.RollBack() != TransactionStatus.RolledBack)
                        throw new InvalidOperationException("Transaction group did not report RolledBack");
                    if (!outcome.Committed && group.HasStarted() && group.GetStatus() != TransactionStatus.RolledBack)
                        throw new InvalidOperationException("Transaction group outcome is not RolledBack");
                }
                finally { group.Dispose(); }
            }
            catch (Exception e) { throw new RollbackFailedException(e, outcome.OpenTransaction); }
        }

        /// <summary>Rolls back the guards of the other documents and closes those the script opened; a guard in doubt raises <see cref="RollbackFailedException"/>.</summary>
        static void ReleaseDocuments(ScriptDocumentScope documents, Outcome outcome)
        {
            try
            {
                documents.Release();
            }
            catch (Exception e) { throw new RollbackFailedException(e, outcome.OpenTransaction); }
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

        static JsonObject ReadModeFailure(ChangeMonitor monitor)
        {
            var failure = ScriptResult.Failure("WRITE_IN_READ_MODE", "The script modified a document in read mode; its changes were undone");
            if (monitor.Others.Count > 0)
                failure["documents"] = Titles(monitor.Others);
            return failure;
        }

        static JsonObject OtherDocumentFailure(ChangeMonitor monitor)
        {
            var failure = ScriptResult.Failure("FOREIGN_DOCUMENT_CHANGED", "The script changed another open document; those changes were undone. --preview and --apply write only to the active document");
            failure["documents"] = Titles(monitor.Others);
            return failure;
        }

        static JsonObject NotClosedFailure(List<string> titles, ScriptOutput output)
        {
            var failure = ScriptResult.Failure("DOCUMENT_NOT_CLOSED", "A document opened by the script could not be closed; it stays open in Revit, unsaved. Tell the owner");
            failure["documents"] = Titles(titles);
            return WithOutput(failure, output);
        }

        static JsonArray Titles(IEnumerable<string> titles) => new JsonArray(titles.Take(MaxForeignDocuments).Select(t => (JsonNode)t).ToArray());

        sealed class ChangeMonitor
        {
            readonly Document target;
            public bool TargetChanged, Failed, NestedRollback, Collect = true;
            public readonly ScriptChanges Changes = new ScriptChanges();
            public readonly List<string> Foreign = new List<string>();
            /// <summary>Other documents changed by the script whose changes are undone (guarded or opened by the script).</summary>
            public readonly List<string> Others = new List<string>();
            public readonly ScriptDocumentScope Documents;
            public readonly List<string> Warnings = new List<string>();
            public readonly List<Document> TemporaryDocuments = new List<Document>();

            public ChangeMonitor(Document target, ScriptDocumentScope documents)
            {
                this.target = target;
                Documents = documents;
            }

            public void OnDocumentChanged(object sender, DocumentChangedEventArgs e)
            {
                if (e.Operation == UndoOperation.TransactionRolledBack)
                    return;
                var changed = e.GetDocument();
                if (changed.Equals(target))
                {
                    if (!Collect)
                        return;
                    if (e.Operation == UndoOperation.TransactionGroupRolledBack)
                    {
                        NestedRollback = true;
                        return;
                    }
                    TargetChanged = true;
                    Changes.Record(e.GetAddedElementIds().Select(x => x.Value), e.GetModifiedElementIds().Select(x => x.Value), e.GetDeletedElementIds().Select(x => x.Value));
                }
                else if (TemporaryDocuments.Contains(changed))
                    return;
                else if (Documents.IsGuarded(changed))
                {
                    // The host's own guard rollback happens once collection stops; a nested group rollback undoes nothing new.
                    if (Collect && e.Operation != UndoOperation.TransactionGroupRolledBack && !Others.Contains(changed.Title))
                        Others.Add(changed.Title);
                }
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
                Failed = true;
                var options = accessor.GetFailureHandlingOptions();
                options.SetClearAfterRollback(true);
                accessor.SetFailureHandlingOptions(options);
                e.SetProcessingResult(FailureProcessingResult.ProceedWithRollBack);
            }
        }
    }
}
