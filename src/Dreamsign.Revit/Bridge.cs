using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Dreamsign.Contracts;
using Autodesk.Revit.UI;
using Autodesk.Revit.DB;

namespace AstraRevitBridge
{
    public class App : IExternalApplication
    {
        internal static string[] Operations;
        internal static readonly object Gate = new object();
        static CancellationTokenSource stop;
        static ExternalEvent evt;
        static Handler handler;
        static Task worker;
        private static DateTime? lastContactUtc;
        internal static DateTime? LastContactUtc
        {
            get
            {
                lock (Gate)
                    return lastContactUtc;
            }
            set
            {
                lock (Gate)
                    lastContactUtc = value;
            }
        }
        internal static bool PanelRegistered;
        public Result OnStartup(UIControlledApplication app)
        {
            Operations = ToolCatalog.Operations.ToArray();
            var panel = app.CreateRibbonPanel(Tab.AddIns, "Dreamsign MCP");
            panel.AddItem(new PushButtonData("DreamsignMCPControl", "Dreamsign\nMCP", typeof(App).Assembly.Location, typeof(ControlPanelCommand).FullName));
            PanelRegistered = true;
            app.ControlledApplication.DocumentClosing += (sender, args) => Handler.Forget(args.Document);
            app.ControlledApplication.DocumentChanged += (sender, args) => Handler.OnDocumentChanged(args.GetDocument());
            handler = new Handler();
            evt = ExternalEvent.Create(handler);
            stop = new CancellationTokenSource();
            worker = Task.Run(() => Serve(stop.Token));
            return Result.Succeeded;
        }
        public Result OnShutdown(UIControlledApplication app)
        {
            stop.Cancel();
            evt.Dispose();
            return Result.Succeeded;
        }
        internal static JsonObject Error(string code, string message)
        {
            return new JsonObject { ["success"] = false, ["code"] = code, ["message"] = message.Length > 400 ? message.Substring(0, 400) : message };
        }
        static async Task Serve(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using (var pipe = new NamedPipeServerStream(ToolCatalog.PipePrefix + Environment.ProcessId, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
                    {
                        await pipe.WaitForConnectionAsync(ct);
                        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            deadline.CancelAfter(45000);
                            var bytes = await ReadRequest(pipe, deadline.Token);
                            var start = DateTime.UtcNow;
                            var (op, id, response) = await Respond(bytes, deadline, ct);
                            response["request_id"] = id;
                            if (response["success"]?.GetValue<bool>() == true)
                                LastContactUtc = DateTime.UtcNow;
                            Log(op, id, start, response);
                            var output = Encoding.UTF8.GetBytes(response.ToJsonString() + "\n");
                            await pipe.WriteAsync(output.AsMemory(), deadline.Token);
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log("transport", "", DateTime.UtcNow, Error("TRANSPORT", ex.Message)); await Task.Delay(200); }
            }
        }
        /// <summary>Reads one request line, without its terminator, up to the request size limit.</summary>
        static async Task<byte[]> ReadRequest(Stream pipe, CancellationToken token)
        {
            var bytes = new List<byte>();
            var b = new byte[1];
            while (await pipe.ReadAsync(b.AsMemory(), token) > 0 && b[0] != 10)
            {
                bytes.Add(b[0]);
                if (bytes.Count > ToolCatalog.RequestBytes)
                    throw new InvalidDataException("Request exceeds 256 KiB");
            }
            return bytes.ToArray();
        }
        /// <summary>Validates a request, compiles a script off the Revit thread, then runs the operation on the Revit thread.</summary>
        static async Task<(string Operation, string Id, JsonObject Response)> Respond(byte[] bytes, CancellationTokenSource deadline, CancellationToken ct)
        {
            string op = "invalid", id = "";
            try
            {
                var req = JsonNode.Parse(Encoding.UTF8.GetString(bytes)).AsObject();
                op = req["operation"]?.GetValue<string>() ?? "";
                id = req["request_id"]?.GetValue<string>() ?? "";
                if (!Operations.Contains(op))
                    throw new ArgumentException("Unknown operation");
                var arguments = req["arguments"] as JsonObject ?? new JsonObject();
                SchemaValidator.Validate(arguments, ToolCatalog.Get(op).Schema);
                var job = new Job { Request = req };
                var isScript = op == "run_script";
                if (isScript)
                {
                    // Scripts compile here, off the Revit thread; a compile error never raises the event.
                    deadline.CancelAfter(ScriptHost.PipeDeadlineBeforeCompileMs);
                    var rejected = ScriptHost.Prepare(arguments, job);
                    if (rejected != null)
                        return (op, id, rejected);
                    // Re-armed after compiling so the full Revit wait and the response always fit.
                    deadline.CancelAfter(ScriptHost.PipeDeadlineAfterCompileMs);
                }
                return (op, id, await RunOnRevitThread(job, isScript ? ScriptHost.WaitMs : 30000, ct));
            }
            catch (Exception ex) { return (op, id, Error("INVALID_REQUEST", ex.Message)); }
        }
        /// <summary>Raises the ExternalEvent for <paramref name="job"/> and waits for its result at most <paramref name="waitMs"/>.</summary>
        static async Task<JsonObject> RunOnRevitThread(Job job, int waitMs, CancellationToken ct)
        {
            // A job still queued when the wait ends is refused, so it can never run after the client was told TIMEOUT_OUTCOME_UNKNOWN.
            job.Expires = DateTime.UtcNow.AddMilliseconds(waitMs);
            handler.Pending = job;
            var raised = evt.Raise();
            if (raised != ExternalEventRequest.Accepted && raised != ExternalEventRequest.Pending)
            {
                Interlocked.CompareExchange(ref handler.Pending, null, job);
                throw new InvalidOperationException("Revit rejected ExternalEvent: " + raised);
            }
            var winner = await Task.WhenAny(job.Done.Task, Task.Delay(waitMs, ct));
            if (winner != job.Done.Task)
            {
                Interlocked.CompareExchange(ref handler.Pending, null, job);
                return Error("TIMEOUT_OUTCOME_UNKNOWN", "Revit busy or operation still running. Read state before retrying a write.");
            }
            return await job.Done.Task;
        }
        static void Log(string op, string id, DateTime start, JsonObject r)
        {
            try
            {
                var dir = Path.Combine(LocalSettings.DefaultDirectory, "logs");
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, "bridge-" + Environment.ProcessId + ".log");
                if (File.Exists(path) && new FileInfo(path).Length > 262144)
                    File.Move(path, path + ".1", true);
                File.AppendAllText(path, new JsonObject { ["utc"] = start.ToString("o"), ["request_id"] = id, ["operation"] = op, ["ms"] = (DateTime.UtcNow - start).TotalMilliseconds, ["success"] = r["success"]?.DeepClone(), ["number_of_elements"] = r["requested"]?.DeepClone() ?? r["count"]?.DeepClone(), ["code"] = r["code"]?.DeepClone() }.ToJsonString() + "\n");
            }
            catch { } // Logging must never affect a transaction.
        }
    }
    class Job
    {
        public JsonObject Request; public DateTime Expires; public object Script; public TaskCompletionSource<JsonObject> Done = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    class Identity
    {
        public string Token = Guid.NewGuid().ToString("N");
    }
    class Handler : IExternalEventHandler
    {
        internal Job Pending;
        static Dictionary<string, Identity> identities = new Dictionary<string, Identity>();
        static Dictionary<string, long> revisions = new Dictionary<string, long>();
        /// <summary>True while a script runs: every change then comes from the script or its groups, and ScriptHost bumps the revisions itself.</summary>
        static bool scriptRunning;

        internal static void OnDocumentChanged(Document d)
        {
            if (!scriptRunning)
                Changed(d);
        }

        static string Key(Document d)
        {
            // Revit gives each open document instance a session hash, including family documents.
            return $"{d.PathName}|{d.Title}|{d.GetHashCode()}";
        }
        internal static void Forget(Document d)
        {
            identities.Remove(Key(d));
            revisions.Remove(Key(d));
        }
        public string GetName()
        {
            return "Astra validated Revit operations";
        }
        public void Execute(UIApplication ui)
        {
            var j = Interlocked.Exchange(ref Pending, null);
            if (j == null)
                return;
            try
            {
                if (DateTime.UtcNow > j.Expires)
                    throw new InvalidOperationException("Request expired before execution; no changes made");
                j.Done.TrySetResult(Dispatch(ui, j.Request, j.Script));
            }
            catch (Exception e) { j.Done.TrySetResult(App.Error("REVIT_ERROR", e.Message)); }
        }
        static string Str(JsonObject o, string k, string fallback = "")
        {
            return o[k]?.GetValue<string>() ?? fallback;
        }
        static string Token(Document d)
        {
            string k = Key(d);
            if (!identities.TryGetValue(k, out var identity))
            {
                identity = new Identity();
                identities.Add(k, identity);
            }
            return identity.Token;
        }
        static long Revision(Document d)
        {
            return revisions.TryGetValue(Key(d), out var value) ? value : 0;
        }
        internal static void Changed(Document d)
        {
            string key = Key(d);
            revisions[key] = Revision(d) + 1;
        }
        /// <summary>Adds the bounded list of documents open in the session, linked models excluded.</summary>
        static JsonObject WithOpenDocuments(UIApplication ui, Document active, JsonObject result)
        {
            OpenDocuments.AddTo(result, ScriptDocumentScope.Session(ui.Application)
                .Select(x => new OpenDocument(x.Title, x.PathName, x.Equals(active), x.IsFamilyDocument)));
            return result;
        }
        static JsonObject Dispatch(UIApplication ui, JsonObject req, object script)
        {
            string op = Str(req, "operation");
            var a = req["arguments"]?.AsObject() ?? new JsonObject();
            var d = ui.ActiveUIDocument?.Document;
            if (Str(req, "expected_document") == "" || d == null || d.Title != Str(req, "expected_document"))
                throw new InvalidOperationException("WRONG_DOCUMENT: target document must be active; no action executed");
            string expectedPath = Str(req, "expected_document_path");
            if (expectedPath != "" && (!Path.IsPathFullyQualified(d.PathName) ||
                !string.Equals(Path.GetFullPath(d.PathName), Path.GetFullPath(expectedPath), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("WRONG_DOCUMENT_PATH: no action executed");
            if (op == "get_active_document")
                return WithOpenDocuments(ui, d, new JsonObject { ["success"] = true, ["document"] = d.Title, ["path"] = d.PathName, ["pid"] = Environment.ProcessId, ["bridge_version"] = ToolCatalog.Version, ["revision"] = Revision(d), ["document_token"] = Token(d), ["revit_version"] = ui.Application.VersionNumber, ["read_only"] = d.IsReadOnly, ["is_family"] = d.IsFamilyDocument, ["ui_available"] = App.PanelRegistered });
            if (op == "run_script")
            {
                if (Str(a, "mode") != "read" && expectedPath == "")
                    return App.Error("WRONG_DOCUMENT_PATH", "Script writes require the authorized document path");
                if (a["document_token"] != null && Str(a, "document_token") != Token(d))
                    return App.Error("DOCUMENT_CHANGED", "The document token does not match the active document");
                scriptRunning = true;
                try
                {
                    return ScriptHost.Run(ui, d, script, a, new ScriptRevisions(Token, Revision, Changed));
                }
                finally { scriptRunning = false; }
            }
            throw new ArgumentException("Unknown operation");
        }
    }
}
