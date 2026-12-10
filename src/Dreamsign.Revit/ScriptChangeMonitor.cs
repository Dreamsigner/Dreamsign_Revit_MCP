using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Dreamsign.Scripting;

namespace AstraRevitBridge
{
    /// <summary>Session token, revision and change notification of a document, owned by the bridge handler.</summary>
    sealed class ScriptRevisions
    {
        public ScriptRevisions(Func<Document, string> tokenOf, Func<Document, long> revisionOf, Action<Document> changed)
        {
            TokenOf = tokenOf;
            RevisionOf = revisionOf;
            Changed = changed;
        }

        public Func<Document, string> TokenOf
        {
            get;
        }
        public Func<Document, long> RevisionOf
        {
            get;
        }
        public Action<Document> Changed
        {
            get;
        }
    }

    /// <summary>Records what a script run changes, per document, and turns Revit failures into reported warnings or rollbacks.</summary>
    sealed class ChangeMonitor
    {
        const int MaxWarnings = 20;
        readonly Document target;
        readonly Func<Document, string> tokenOf;
        public bool TargetChanged, Failed, NestedRollback, Collect = true;
        /// <summary>The active document's group could not be confirmed as rolled back.</summary>
        public bool ActiveRollbackFailed;
        public readonly ScriptChangeSet Changes = new ScriptChangeSet();
        /// <summary>Documents changed by the script that the host could not frame: their changes are NOT undone.</summary>
        public readonly List<Document> Foreign = new List<Document>();
        /// <summary>Titles of the other documents changed by the script (framed or opened).</summary>
        public readonly List<string> Others = new List<string>();
        /// <summary>Titles of the documents opened by Open and changed; their changes are lost when they close.</summary>
        public readonly List<string> Opened = new List<string>();
        /// <summary>Outcome of each document group handled by an apply, in assimilation order.</summary>
        public readonly List<(Document Document, string Title, string Path, string Status)> Commits = new List<(Document, string, string, string)>();
        public readonly ScriptDocumentScope Documents;
        public readonly List<string> Warnings = new List<string>();
        public readonly List<Document> TemporaryDocuments = new List<Document>();

        public ChangeMonitor(Document target, ScriptDocumentScope documents, Func<Document, string> tokenOf)
        {
            this.target = target;
            this.tokenOf = tokenOf;
            Documents = documents;
        }

        public ScriptChanges ChangesOf(Document document)
            => Changes.For(tokenOf(document), document.Title, document.PathName, document.Equals(target));

        public bool Touches(Document document) => Changes.Touches(tokenOf(document));

        public void OnDocumentChanged(object sender, DocumentChangedEventArgs e)
        {
            if (e.Operation == UndoOperation.TransactionRolledBack)
                return;
            var changed = e.GetDocument();
            if (TemporaryDocuments.Contains(changed))
                return;
            var framed = changed.Equals(target) || Documents.IsFramed(changed);
            if (!framed && !Documents.IsOpened(changed))
            {
                if (!Foreign.Contains(changed))
                    Foreign.Add(changed);
                return;
            }
            // The host's own rollbacks and assimilations happen once collection stops.
            if (!Collect)
                return;
            if (e.Operation == UndoOperation.TransactionGroupRolledBack)
            {
                // Closing an opened document discards everything anyway; a framed one would be reported wrongly.
                NestedRollback |= framed;
                return;
            }
            if (changed.Equals(target))
                TargetChanged = true;
            else
                AddOnce(Others, changed.Title);
            if (framed)
                ChangesOf(changed).Record(e.GetAddedElementIds().Select(x => x.Value), e.GetModifiedElementIds().Select(x => x.Value), e.GetDeletedElementIds().Select(x => x.Value));
            else
                AddOnce(Opened, changed.Title);
        }

        static void AddOnce(List<string> titles, string title)
        {
            if (!titles.Contains(title))
                titles.Add(title);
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
