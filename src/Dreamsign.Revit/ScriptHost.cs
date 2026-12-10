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
        const int MaxForeignDocuments = 20;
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

        /// <summary>Runs a compiled script. The bridge ignores document changes meanwhile; revisions are bumped here, through <paramref name="revisions"/>.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsonObject Run(UIApplication ui, Document doc, object compiled, JsonObject arguments, ScriptRevisions revisions)
        {
            var mode = arguments["mode"]?.GetValue<string>() ?? "read";
            var writing = mode != "read";
            if (writing && (doc.IsReadOnly || doc.IsModifiable))
                return ScriptResult.Failure("DOCUMENT_UNAVAILABLE", "The document is unavailable for a script transaction");
            var script = compiled as CompiledScript ?? throw new InvalidOperationException("Script was not compiled before execution");
            var app = ui.Application;
            var token = revisions.TokenOf(doc);
            var revision = revisions.RevisionOf(doc);
            var context = new ScriptPlanContext(token, revision, ui.ActiveUIDocument.ActiveView.Id.Value);
            // Taken before the script runs, so documents it opens with Open are never part of a plan.
            var session = SessionRevisions(app, revisions);
            ScriptPlan plan = null;
            if (mode == "apply")
            {
                var error = Plans.Consume(arguments["plan_id"].GetValue<string>(), script.Hash, context, session, out plan);
                if (error != null)
                    return ScriptResult.Failure(error, "The script plan is invalid, expired, already used, or no longer matches the documents");
            }
            var output = new ScriptOutput(arguments["max_output"]?.GetValue<int>() ?? ToolCatalog.ScriptMaxOutputDefault);
            var monitor = new ChangeMonitor(doc, new ScriptDocumentScope(app, doc), revisions.TokenOf);
            app.DocumentChanged += monitor.OnDocumentChanged;
            app.FailuresProcessing += monitor.OnFailuresProcessing;
            var previousContext = SynchronizationContext.Current;
            var watch = Stopwatch.StartNew();
            var rollbackFailed = false;
            JsonObject result;
            try
            {
                SynchronizationContext.SetSynchronizationContext(null);
                var globals = new RevitScriptGlobals(ui.ActiveUIDocument, output, monitor.Documents, writing ? MassSurfaceFactory(doc, monitor) : null);
                var outcome = RunGuarded(doc, script, globals, mode, monitor, plan, ui, context.ViewId);
                result = Classify(outcome, monitor, output, mode);
                if (result["success"]?.GetValue<bool>() == true && mode == "preview")
                    AddPlan(result, Plans.Create(script.Hash, context, monitor.Changes, session), token, revision);
                AddEffects(result, outcome, monitor, writing);
            }
            catch (RollbackFailedException e)
            {
                rollbackFailed = true;
                result = RollbackFailure(e, doc, monitor);
            }
            finally
            {
                BumpRevisions(doc, monitor, revisions, rollbackFailed);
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
                monitor.ChangesOf(doc).RecordInput(Convert.ToHexString(SHA256.HashData(template)));
                template.Position = 0;
                ScriptDeadline.Check();
                return ConceptualMassSurface.Create(doc, name, template, outline, monitor.TemporaryDocuments.Add);
            };
        }

        /// <summary>Maps a guarded run to its result; the first matching failure wins.</summary>
        static JsonObject Classify(Outcome outcome, ChangeMonitor monitor, ScriptOutput output, string mode)
        {
            var writing = mode != "read";
            return outcome.Partial ? PartialFailure(monitor)
                : monitor.Foreign.Count > 0 ? ForeignFailure(monitor)
                : monitor.Documents.NotClosed.Count > 0 ? NotClosedFailure(monitor.Documents.NotClosed, outcome.Committed, output)
                : writing && monitor.Opened.Count > 0 ? WithOutput(OpenedDocumentFailure(monitor), output)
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

        /// <summary>Revision of every document open in the session (linked models excluded), by token. A plan binds them all.</summary>
        static Dictionary<string, long> SessionRevisions(Autodesk.Revit.ApplicationServices.Application app, ScriptRevisions revisions)
        {
            var result = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var document in ScriptDocumentScope.Session(app))
                result[revisions.TokenOf(document)] = revisions.RevisionOf(document);
            return result;
        }

        /// <summary>
        /// The only place revisions change after a script: each document committed or in doubt and each unframed document
        /// changed; after ROLLBACK_FAILED, every framed document and the active one as well.
        /// </summary>
        static void BumpRevisions(Document doc, ChangeMonitor monitor, ScriptRevisions revisions, bool rollbackFailed)
        {
            var documents = monitor.Commits.Where(c => c.Status != CommitStatus.RolledBack).Select(c => c.Document).Concat(monitor.Foreign);
            if (rollbackFailed)
                documents = documents.Concat(monitor.Documents.Framed).Append(doc);
            var done = new List<Document>();
            foreach (var document in documents)
            {
                if (done.Any(d => ReferenceEquals(d, document)) || !document.IsValidObject)
                    continue;
                done.Add(document);
                revisions.Changed(document);
            }
        }

        /// <summary>Title and path of a document, or a placeholder once Revit no longer exposes it.</summary>
        static (string Title, string Path) Identify(Document document)
        {
            try
            {
                return (document.Title, document.PathName);
            }
            catch (Exception) { return ("(closed document)", ""); } // Only the report label is lost.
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

        static JsonObject RollbackFailure(RollbackFailedException e, Document doc, ChangeMonitor monitor)
        {
            var result = ScriptResult.Failure("ROLLBACK_FAILED", "Transaction group outcome is unknown (" + e.Message + "). Inspect the model before any further action");
            var failed = monitor.Documents.RollbackFailures.ToList();
            if (monitor.ActiveRollbackFailed)
                failed.Add(doc);
            // Assimilated or failed groups are listed with their outcome; otherwise the unframed documents changed, as before.
            if (monitor.Commits.Count > 0 || failed.Count > 0)
            {
                ScriptResult.AddDocumentStatuses(result, RollbackStatuses(monitor, failed));
                if (monitor.Foreign.Count > 0)
                    result["foreign_documents"] = Titles(ForeignTitles(monitor));
            }
            else if (monitor.Foreign.Count > 0)
                result["documents"] = Titles(ForeignTitles(monitor));
            result["outcome_unknown"] = true;
            if (monitor.Documents.NotClosed.Count > 0)
                result["documents_not_closed"] = Titles(monitor.Documents.NotClosed);
            if (e.OpenTransaction)
                result["open_transaction"] = true;
            return result;
        }

        /// <summary>Commit outcomes, where a group that did not end rolled back becomes unknown, followed by the other failed groups.</summary>
        static List<(string Document, string Path, string Status)> RollbackStatuses(ChangeMonitor monitor, List<Document> failed)
        {
            bool Failed(Document d) => failed.Any(f => ReferenceEquals(f, d));
            var statuses = monitor.Commits.Select(c => (c.Title, c.Path, Failed(c.Document) ? CommitStatus.Unknown : c.Status)).ToList();
            foreach (var document in failed.Where(f => !monitor.Commits.Any(c => ReferenceEquals(c.Document, f))))
            {
                var (title, path) = Identify(document);
                statuses.Add((title, path, CommitStatus.Unknown));
            }
            return statuses;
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
            /// <summary>Committed: at least one document committed. Partial: a later one did not.</summary>
            public bool Awaited, OpenTransaction, Committed, ActiveCommitted, Partial, Mismatch;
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
                monitor.Documents.FrameOthers();
                Execute(script, globals, outcome);
                if (mode == "read")
                    return outcome;
                CheckWriteContext(doc, ui, viewId, monitor.Documents);
                if (mode == "apply" && !outcome.Awaited && !monitor.Failed && !monitor.NestedRollback && monitor.Foreign.Count == 0 && monitor.Opened.Count == 0)
                {
                    outcome.Mismatch = !plan.Changes.Matches(monitor.Changes);
                    if (outcome.Mismatch)
                        return outcome;
                    monitor.Collect = false;
                    Commit(doc, group, monitor, outcome);
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { outcome.Error = e; }
            finally
            {
                outcome.OpenTransaction = new[] { doc }.Concat(monitor.Documents.Framed).Any(d => d.IsValidObject && d.IsModifiable);
                monitor.Collect = false;
                CloseAll(group, monitor, outcome);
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

        /// <summary>A write must end on the same document and view, with every transaction closed in every framed document.</summary>
        static void CheckWriteContext(Document doc, UIApplication ui, long viewId, ScriptDocumentScope documents)
        {
            if (!doc.IsValidObject || !doc.Equals(ui.ActiveUIDocument?.Document))
                throw new InvalidOperationException("Active document changed during script execution");
            if (ui.ActiveUIDocument.ActiveView.Id.Value != viewId)
                throw new InvalidOperationException("Active view changed during script execution");
            if (doc.IsModifiable)
                throw new InvalidOperationException("The script left a transaction open");
            var open = documents.Framed.FirstOrDefault(d => d.IsValidObject && d.IsModifiable);
            if (open != null)
                throw new InvalidOperationException("The script left a transaction open in " + open.Title);
        }

        /// <summary>
        /// Assimilates the group of each touched document, the other documents first in title order and the active one last
        /// (also when nothing was touched). Revit has no multi-document transaction: once one has committed, a later failure is partial.
        /// </summary>
        static void Commit(Document doc, TransactionGroup group, ChangeMonitor monitor, Outcome outcome)
        {
            var steps = monitor.Documents.Framed.Where(monitor.Touches)
                .OrderBy(d => d.Title, StringComparer.Ordinal).ThenBy(d => d.PathName, StringComparer.Ordinal)
                .Select(d => (Document: d, Assimilate: (Func<string>)(() => monitor.Documents.Assimilate(d)))).ToList();
            if (monitor.Touches(doc) || steps.Count == 0)
                steps.Add((doc, () => ScriptDocumentScope.Assimilate(group)));
            foreach (var (document, assimilate) in steps)
            {
                // Read before assimilating: a failing read must never hide a commit.
                var (title, path) = Identify(document);
                var status = outcome.Partial ? CommitStatus.RolledBack : assimilate();
                monitor.Commits.Add((document, title, path, status));
                if (status != CommitStatus.Committed)
                {
                    if (!outcome.Committed)
                        throw new InvalidOperationException("Transaction group assimilation did not commit in " + title);
                    outcome.Partial = true;
                    continue;
                }
                outcome.Committed = true;
                outcome.ActiveCommitted |= document.Equals(doc);
            }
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
                    if (!outcome.ActiveCommitted && group.HasStarted() && group.GetStatus() != TransactionStatus.RolledBack)
                        throw new InvalidOperationException("Transaction group outcome is not RolledBack");
                }
                finally { group.Dispose(); }
            }
            catch (Exception e) { throw new RollbackFailedException(e, outcome.OpenTransaction); }
        }

        /// <summary>
        /// Closes the active group, then always releases the other documents. Any group in doubt raises one
        /// <see cref="RollbackFailedException"/> that keeps the messages of both steps.
        /// </summary>
        static void CloseAll(TransactionGroup group, ChangeMonitor monitor, Outcome outcome)
        {
            RollbackFailedException first = null;
            try
            {
                if (group != null)
                    CloseGroup(group, outcome);
            }
            catch (RollbackFailedException e)
            {
                first = e;
                monitor.ActiveRollbackFailed = true;
            }
            try
            {
                monitor.Documents.Release();
            }
            catch (Exception e)
            {
                var inner = first == null ? e : new InvalidOperationException(first.Message + "; " + e.Message, new AggregateException(first.InnerException, e));
                throw new RollbackFailedException(inner, outcome.OpenTransaction);
            }
            if (first != null)
                throw first;
        }

        static JsonObject WithOutput(JsonObject failure, ScriptOutput output)
        {
            failure["output"] = output.Lines.DeepClone();
            failure["truncated"] = output.Truncated;
            return failure;
        }

        static JsonObject PartialFailure(ChangeMonitor monitor)
        {
            var failure = ScriptResult.Failure("PARTIAL_APPLY", "Revit committed the script in some documents only (see documents). Inspect every listed document before any further action; never re-run the apply");
            ScriptResult.AddDocumentStatuses(failure, monitor.Commits.Select(c => (c.Title, c.Path, c.Status)).ToList());
            failure["changes_applied"] = true;
            if (monitor.Documents.NotClosed.Count > 0)
                failure["documents_not_closed"] = Titles(monitor.Documents.NotClosed);
            return failure;
        }

        static JsonObject ForeignFailure(ChangeMonitor monitor)
        {
            var failure = ScriptResult.Failure("FOREIGN_DOCUMENT_CHANGED", "The script changed a document the host could not frame (for example one created by the script). Those changes were NOT undone; the other changes were. Inspect the listed documents");
            failure["documents"] = Titles(ForeignTitles(monitor));
            failure["changes_applied"] = true;
            return failure;
        }

        static IEnumerable<string> ForeignTitles(ChangeMonitor monitor) => monitor.Foreign.Select(d => d.IsValidObject ? d.Title : "(closed document)");

        static JsonObject OpenedDocumentFailure(ChangeMonitor monitor)
        {
            var failure = ScriptResult.Failure("OPENED_DOCUMENT_CHANGED", "The script changed a document opened by Open. Documents opened by Open are read-only until saving is supported; all changes were undone");
            failure["documents"] = Titles(monitor.Opened);
            return failure;
        }

        static JsonObject ReadModeFailure(ChangeMonitor monitor)
        {
            var failure = ScriptResult.Failure("WRITE_IN_READ_MODE", "The script modified a document in read mode; its changes were undone");
            if (monitor.Others.Count > 0)
                failure["documents"] = Titles(monitor.Others);
            return failure;
        }

        static JsonObject NotClosedFailure(List<string> titles, bool committed, ScriptOutput output)
        {
            var message = "A document opened by the script could not be closed; it stays open in Revit, unsaved. Tell the owner";
            if (committed)
                message += ". The script changes WERE committed (changes_applied:true): never run the apply again";
            var failure = ScriptResult.Failure("DOCUMENT_NOT_CLOSED", message);
            failure["documents"] = Titles(titles);
            return WithOutput(failure, output);
        }

        static JsonArray Titles(IEnumerable<string> titles) => new JsonArray(titles.Take(MaxForeignDocuments).Select(t => (JsonNode)t).ToArray());
    }
}
