using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Dreamsign.Contracts;

namespace AstraRevitBridge
{
    /// <summary>Outcome of one document in an apply, as reported by PARTIAL_APPLY.</summary>
    static class CommitStatus
    {
        public const string Committed = "committed", RolledBack = "rolled_back", Unknown = "unknown";
    }

    /// <summary>
    /// The open documents a script may use besides the active one. Frames every other editable document with a
    /// transaction group that is rolled back unless assimilated, and closes without saving the documents the script opened.
    /// </summary>
    sealed class ScriptDocumentScope
    {
        readonly Application app;
        readonly Document active;
        readonly List<(Document Document, string Title, TransactionGroup Group)> frames = new List<(Document, string, TransactionGroup)>();
        readonly List<TransactionGroup> committed = new List<TransactionGroup>();
        readonly List<Document> opened = new List<Document>();

        public ScriptDocumentScope(Application app, Document active)
        {
            this.app = app;
            this.active = active;
        }

        /// <summary>Titles of the script-opened documents that could not be closed.</summary>
        public List<string> NotClosed { get; } = new List<string>();

        /// <summary>Framed documents whose group <see cref="Release"/> could not confirm as rolled back.</summary>
        public List<Document> RollbackFailures { get; } = new List<Document>();

        /// <summary>Documents open in the session, without linked models.</summary>
        public IReadOnlyList<Document> All() => Session(app).ToList();

        internal static IEnumerable<Document> Session(Application application)
            => application.Documents.Cast<Document>().Where(d => d.IsValidObject && !d.IsLinked);

        public Document ByTitle(string title) => OpenDocuments.ByTitle(All(), d => d.Title, d => d.PathName, title);

        /// <summary>Returns the open document with this path, or opens the file in the background until the script ends.</summary>
        public Document Open(string path)
        {
            var full = OpenDocuments.ValidateOpenPath(path);
            var existing = All().FirstOrDefault(d => OpenDocuments.SamePath(d.PathName, full));
            if (existing != null)
                return existing;
            var options = new OpenOptions();
            // A workshared file is detached so the script never touches its central model; it is never saved.
            if (BasicFileInfo.Extract(full).IsWorkshared)
                options.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets;
            var document = app.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(full), options)
                ?? throw new InvalidOperationException("Revit did not open " + full);
            opened.Add(document);
            return document;
        }

        /// <summary>The other documents framed by <see cref="FrameOthers"/>.</summary>
        public IEnumerable<Document> Framed => frames.Select(f => f.Document);

        /// <summary>True when a change to <paramref name="document"/> is in a group the host can roll back or assimilate.</summary>
        public bool IsFramed(Document document) => frames.Any(f => f.Document.Equals(document));

        /// <summary>True for a document opened by <see cref="Open"/>: it is closed without saving, so its changes are always lost.</summary>
        public bool IsOpened(Document document) => opened.Contains(document);

        /// <summary>Opens a transaction group on every other editable document; one that refuses stays unframed.</summary>
        public void FrameOthers()
        {
            foreach (var document in All())
            {
                if (document.Equals(active) || document.IsReadOnly || document.IsModifiable)
                    continue;
                var group = new TransactionGroup(document, "Dreamsign script");
                try
                {
                    if (group.Start() == TransactionStatus.Started)
                    {
                        frames.Add((document, document.Title, group));
                        continue;
                    }
                }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
                group.Dispose();
            }
        }

        /// <summary>Assimilates the group of a framed document; returns a <see cref="CommitStatus"/>.</summary>
        public string Assimilate(Document document)
        {
            var group = frames.First(f => f.Document.Equals(document)).Group;
            var status = Assimilate(group);
            if (status == CommitStatus.Committed)
                committed.Add(group);
            return status;
        }

        /// <summary>Assimilates <paramref name="group"/>; any doubt about its outcome gives <see cref="CommitStatus.Unknown"/>.</summary>
        internal static string Assimilate(TransactionGroup group)
        {
            try
            {
                if (group.Assimilate() == TransactionStatus.Committed)
                    return CommitStatus.Committed;
                return group.GetStatus() == TransactionStatus.RolledBack ? CommitStatus.RolledBack : CommitStatus.Unknown;
            }
            catch (Exception) { return CommitStatus.Unknown; } // Reported to the caller, never retried.
        }

        /// <summary>
        /// Rolls back every group that was not assimilated, then closes the opened documents without saving. Throws when a
        /// group did not end rolled back. Call once; the lists are kept so late change events of these documents are still recognized.
        /// </summary>
        public void Release()
        {
            var failed = new List<string>();
            try
            {
                // Titles captured when framing: a document that became invalid must not stop the other rollbacks.
                foreach (var (document, title, group) in frames)
                {
                    if (RollBack(group, committed.Any(g => ReferenceEquals(g, group))))
                        continue;
                    RollbackFailures.Add(document);
                    failed.Add(title);
                }
            }
            finally { CloseOpened(); }
            if (failed.Count > 0)
                throw new InvalidOperationException("Transaction group rollback failed in: " + string.Join(", ", failed));
        }

        static bool RollBack(TransactionGroup group, bool wasCommitted)
        {
            try
            {
                if (!group.HasStarted() || wasCommitted)
                    return true;
                if (!group.HasEnded())
                    return group.RollBack() == TransactionStatus.RolledBack;
                return group.GetStatus() == TransactionStatus.RolledBack;
            }
            catch (Exception) { return false; } // Reported by Release as a rollback failure.
            finally { group.Dispose(); }
        }

        void CloseOpened()
        {
            foreach (var document in opened)
            {
                if (!document.IsValidObject)
                    continue;
                var title = document.Title;
                try
                {
                    if (document.Close(false))
                        continue;
                }
                catch (Exception) { } // Reported through NotClosed.
                NotClosed.Add(title);
            }
        }
    }
}
