using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Dreamsign.Scripting;

namespace AstraRevitBridge;

internal static class ConceptualMassSurface
{
    public static FamilyInstance Create(Document project, string name, Stream template, CurveLoop outline, Action<Document> registerTemporaryDocument)
    {
        ValidateArguments(project, name, template, outline, registerTemporaryDocument);
        var curves = outline.ToList();
        if (curves.Count == 0 || curves.Any(c => !c.IsBound || c.Length <= project.Application.ShortCurveTolerance))
            throw new ArgumentException("The outline contains an invalid or short curve.", nameof(outline));

        XYZ origin = curves[0].GetEndPoint(0);
        Transform toLocal = Transform.CreateTranslation(origin.Negate());
        CurveLoop localLoop = CurveLoop.Create(curves.Select(c => c.CreateTransformed(toLocal)).ToList());
        string directory = Path.Combine(Path.GetTempPath(), "Dreamsign_MCP_" + Guid.NewGuid().ToString("N"));
        string familyPath = Path.Combine(directory, name + ".rfa");
        string templatePath = Path.Combine(directory, "template.rft");
        Directory.CreateDirectory(directory);
        Document familyDoc = null;
        try
        {
            using (var snapshot = new FileStream(templatePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                template.CopyTo(snapshot);
            familyDoc = project.Application.NewFamilyDocument(templatePath);
            if (familyDoc == null)
                throw new InvalidOperationException("Could not create the temporary family document.");
            registerTemporaryDocument(familyDoc);
            if (!familyDoc.IsFamilyDocument || familyDoc.OwnerFamily == null || !familyDoc.OwnerFamily.IsConceptualMassFamily)
                throw new ArgumentException("The template must be a conceptual mass family template.", nameof(template));

            AddSurface(familyDoc, localLoop);
            familyDoc.SaveAs(familyPath, new SaveAsOptions { OverwriteExistingFile = false });
            if (!familyDoc.Close(false))
                throw new InvalidOperationException("The temporary family document did not close.");
            familyDoc = null;
            return Place(project, familyPath, name, origin, outline, curves);
        }
        finally
        {
            if (familyDoc != null && familyDoc.IsValidObject && !familyDoc.Close(false))
                throw new InvalidOperationException("The temporary family document did not close.");
            DeleteDirectory(directory);
        }
    }

    private static void ValidateArguments(Document project, string name, Stream template, CurveLoop outline, Action<Document> registerTemporaryDocument)
    {
        if (project == null || project.IsFamilyDocument || project.IsReadOnly || project.IsModifiable)
            throw new ArgumentException("An editable project without an open transaction is required.", nameof(project));
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name != Path.GetFileName(name))
            throw new ArgumentException("A valid family name is required.", nameof(name));
        if (template == null || !template.CanRead)
            throw new ArgumentException("A readable conceptual mass template is required.", nameof(template));
        if (outline == null || outline.IsOpen() || !outline.HasPlane())
            throw new ArgumentException("The outline must be a closed planar loop.", nameof(outline));
        if (registerTemporaryDocument == null)
            throw new ArgumentNullException(nameof(registerTemporaryDocument));
        if (new FilteredElementCollector(project).OfClass(typeof(Family)).Cast<Family>().Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("A family with this name already exists.");
    }

    /// <summary>Draws the outline in the family and caps it with a single surface.</summary>
    private static void AddSurface(Document familyDoc, CurveLoop localLoop)
    {
        using var transaction = new Transaction(familyDoc, "Create mass surface");
        if (transaction.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Could not start the family surface transaction.");
        SketchPlane sketch = SketchPlane.Create(familyDoc, localLoop.GetPlane());
        var references = new ReferenceArray();
        foreach (Curve curve in localLoop)
        {
            ScriptDeadline.Check();
            ModelCurve modelCurve = familyDoc.FamilyCreate.NewModelCurve(curve, sketch);
            references.Append(modelCurve.GeometryCurve.Reference);
        }
        if (familyDoc.FamilyCreate.NewFormByCap(true, references) == null)
            throw new InvalidOperationException("Revit did not create the surface.");
        if (transaction.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("The family surface transaction did not commit.");
    }

    /// <summary>Loads the saved family into the project, places it at <paramref name="origin"/> and verifies its face.</summary>
    private static FamilyInstance Place(Document project, string familyPath, string name, XYZ origin, CurveLoop outline, IReadOnlyList<Curve> curves)
    {
        using var transaction = new Transaction(project, "Place mass surface");
        ScriptDeadline.Check();
        if (transaction.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Could not start the placement transaction.");
        if (!project.LoadFamily(familyPath, out Family family) || family == null || !family.IsConceptualMassFamily ||
            family.IsInPlace || !string.Equals(family.Name, name, StringComparison.Ordinal))
            throw new InvalidOperationException("The conceptual mass family could not be loaded.");
        FamilySymbol symbol = family.GetFamilySymbolIds().Select(id => project.GetElement(id)).OfType<FamilySymbol>().FirstOrDefault();
        if (symbol == null)
            throw new InvalidOperationException("The mass family has no type to place.");
        if (!symbol.IsActive)
            symbol.Activate();
        FamilyInstance instance = project.Create.NewFamilyInstance(origin, symbol, StructuralType.NonStructural);
        if (instance == null)
            throw new InvalidOperationException("The mass instance could not be placed.");
        project.Regenerate();
        VerifyOutline(instance, outline, curves);
        if (transaction.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("The placement transaction did not commit.");
        return instance;
    }

    private static void DeleteDirectory(string directory)
    {
        if (!Directory.Exists(directory))
            return;
        foreach (string file in Directory.GetFiles(directory))
            File.Delete(file);
        Directory.Delete(directory);
    }

    private const double GeometryTolerance = 1e-5; // Revit internal length units (feet).

    private static void VerifyOutline(FamilyInstance instance, CurveLoop outline, IReadOnlyList<Curve> expected)
    {
        using var options = new Options { DetailLevel = ViewDetailLevel.Fine, IncludeNonVisibleObjects = true };
        var faces = GetFaces(instance.get_Geometry(options)).Take(2).ToList();
        if (faces.Count != 1 || faces[0] is not PlanarFace face || face.EdgeLoops.Size != 1)
            throw new InvalidOperationException("The placed family must have one planar face with one boundary.");

        Plane plane = outline.GetPlane();
        if (face.FaceNormal.CrossProduct(plane.Normal).GetLength() > GeometryTolerance ||
            Math.Abs(plane.Normal.DotProduct(face.Origin - plane.Origin)) > GeometryTolerance)
            throw new InvalidOperationException("The placed face does not lie on the requested plane.");

        var edges = face.GetEdgesAsCurveLoops().Single().ToList();
        if (!MatchesBoundary(expected, edges) || !MatchesBoundary(edges, expected))
            throw new InvalidOperationException("The placed surface outline does not match the requested outline.");
    }

    private static IEnumerable<Face> GetFaces(GeometryElement geometry)
    {
        if (geometry == null)
            yield break;
        foreach (GeometryObject item in geometry)
        {
            if (item is Solid solid)
            {
                foreach (Face face in solid.Faces)
                    yield return face;
            }
            else if (item is GeometryInstance instance)
            {
                foreach (Face face in GetFaces(instance.GetInstanceGeometry()))
                    yield return face;
            }
        }
    }

    private static bool MatchesBoundary(IEnumerable<Curve> source, IReadOnlyList<Curve> boundary)
    {
        foreach (Curve curve in source)
        {
            ScriptDeadline.Check();
            var samples = curve.Tessellate().Append(curve.Evaluate(0.5, true));
            if (samples.Any(point => !boundary.Any(edge => IsOnEdge(edge, point))))
                return false;
        }
        return true;
    }

    private static bool IsOnEdge(Curve curve, XYZ point)
    {
        if (point.DistanceTo(curve.GetEndPoint(0)) <= GeometryTolerance ||
            point.DistanceTo(curve.GetEndPoint(1)) <= GeometryTolerance)
            return true;
        try
        {
            IntersectionResult result = curve.Project(point);
            return result != null && result.Distance <= GeometryTolerance && curve.IsInside(result.Parameter);
        }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException)
        {
            // A point at the center of a circular arc has no unique projection.
            return false;
        }
    }
}
