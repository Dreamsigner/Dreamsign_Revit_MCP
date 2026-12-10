using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Dreamsign.Contracts;

namespace AstraRevitBridge
{
    /// <summary>
    /// The open documents a script may read besides the active one. Guards every other editable document with a
    /// transaction group that is always rolled back, and closes without saving the documents the script opened.
    /// </summary>
    sealed class ScriptDocumentScope
    {
        readonly Application app;
        readonly Document active;
        readonly List<(Document Document, TransactionGroup Group)> guards = new List<(Document, TransactionGroup)>();
        readonly List<Document> opened = new List<Document>();

        public ScriptDocumentScope(Application app, Document active)
        {
            this.app = app;
            this.active = active;
        }

        /// <summary>Titles of the script-opened documents that could not be closed.</summary>
        public List<string> NotClosed { get; } = new List<string>();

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

        /// <summary>True when a change to <paramref name="document"/> is undone at the end of the script.</summary>
        public bool IsGuarded(Document document)
            => opened.Contains(document) || guards.Any(g => g.Document.Equals(document));

        /// <summary>Opens a transaction group on every other editable document; one that refuses stays unguarded.</summary>
        public void GuardOthers()
        {
            foreach (var document in All())
            {
                if (document.Equals(active) || document.IsReadOnly || document.IsModifiable)
                    continue;
                var group = new TransactionGroup(document, "Dreamsign script guard");
                try
                {
                    if (group.Start() == TransactionStatus.Started)
                    {
                        guards.Add((document, group));
                        continue;
                    }
                }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
                group.Dispose();
            }
        }

        /// <summary>
        /// Rolls back every guard, then closes the opened documents without saving. Throws when a guard did not roll back.
        /// Call once; the lists are kept so late change events of these documents are still recognized.
        /// </summary>
        public void Release()
        {
            var failed = new List<string>();
            try
            {
                foreach (var (document, group) in guards)
                    if (!RollBack(group))
                        failed.Add(document.Title);
            }
            finally { CloseOpened(); }
            if (failed.Count > 0)
                throw new InvalidOperationException("Transaction group rollback failed in: " + string.Join(", ", failed));
        }

        static bool RollBack(TransactionGroup group)
        {
            try
            {
                return !group.HasStarted() || group.HasEnded() || group.RollBack() == TransactionStatus.RolledBack;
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
