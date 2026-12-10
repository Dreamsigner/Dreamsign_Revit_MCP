using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Dreamsign.Contracts;
using Dreamsign.Scripting;

namespace AstraRevitBridge
{
    /// <summary>Globals visible to a Code Mode script. Every helper checks the cooperative deadline set by the host.</summary>
    public sealed class RevitScriptGlobals
    {
        private const int DeadlineCheckInterval = 256;

        private readonly Func<string, string, CurveLoop, FamilyInstance> createMassSurface;
        private readonly ScriptDocumentScope documents;

        internal RevitScriptGlobals(UIDocument uiDoc, ScriptOutput output, ScriptDocumentScope documents, Func<string, string, CurveLoop, FamilyInstance> createMassSurface)
        {
            UiDoc = uiDoc;
            Doc = uiDoc.Document;
            Out = output;
            this.documents = documents;
            this.createMassSurface = createMassSurface;
        }

        public Document Doc
        {
            get;
        }
        public UIDocument UiDoc
        {
            get;
        }
        public ScriptOutput Out
        {
            get;
        }

        /// <summary>Documents open in the Revit session, including <see cref="Doc"/> and those opened by <see cref="Open"/>; linked models excluded.</summary>
        public IReadOnlyList<Document> Docs
        {
            get
            {
                CheckDeadline();
                return documents.All();
            }
        }

        /// <summary>The open document with exactly this title; throws when none or several match.</summary>
        public Document DocByTitle(string title)
        {
            CheckDeadline();
            return documents.ByTitle(title);
        }

        /// <summary>The open document with this .rvt/.rfa path, or the file opened in the background and closed without saving when the script ends.</summary>
        public Document Open(string path)
        {
            CheckDeadline();
            var document = documents.Open(path);
            CheckDeadline();
            return document;
        }

        public double M(double meters)
        {
            CheckDeadline();
            return UnitUtils.ConvertToInternalUnits(meters, UnitTypeId.Meters);
        }

        public double ToM(double internalLength)
        {
            CheckDeadline();
            return UnitUtils.ConvertFromInternalUnits(internalLength, UnitTypeId.Meters);
        }

        public double ToM2(double internalArea)
        {
            CheckDeadline();
            return UnitUtils.ConvertFromInternalUnits(internalArea, UnitTypeId.SquareMeters);
        }

        public IEnumerable<T> Elements<T>() where T : Element
        {
            CheckDeadline();
            IEnumerable<T> query;
            try
            {
                query = new FilteredElementCollector(Doc).OfClass(typeof(T)).Cast<T>();
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                // Some API classes (Room, Area...) are not native filter classes; scan instances and types instead.
                query = new FilteredElementCollector(Doc).WherePasses(new LogicalOrFilter(new ElementIsElementTypeFilter(false), new ElementIsElementTypeFilter(true))).OfType<T>();
            }
            return Guard(query);
        }

        public IEnumerable<Element> OfCategory(BuiltInCategory c)
        {
            CheckDeadline();
            return Guard(new FilteredElementCollector(Doc).WhereElementIsNotElementType().OfCategory(c));
        }

        public Element ById(long id)
        {
            CheckDeadline();
            return Doc.GetElement(new ElementId(id));
        }

        public string TestName(string s)
        {
            CheckDeadline();
            var name = s ?? "";
            return name.StartsWith(ToolCatalog.TestProjectPrefix, StringComparison.Ordinal) ? name : ToolCatalog.TestProjectPrefix + name;
        }

        /// <summary>Creates and places a single-face loadable conceptual mass; write modes only.</summary>
        public FamilyInstance CreateMassSurface(string name, string templatePath, CurveLoop outline)
        {
            CheckDeadline();
            if (createMassSurface == null)
                throw new InvalidOperationException("CreateMassSurface requires --preview or --apply");
            return createMassSurface(name, templatePath, outline);
        }

        /// <summary>Same check the compiler inserts into loops: throws <see cref="ScriptTimeoutException"/> past the host's deadline.</summary>
        public void CheckDeadline() => ScriptDeadline.Check();

        private IEnumerable<T> Guard<T>(IEnumerable<T> items)
        {
            var count = 0;
            foreach (var item in items)
            {
                if (++count % DeadlineCheckInterval == 0)
                    CheckDeadline();
                yield return item;
            }
        }
    }
}
