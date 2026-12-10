namespace Dreamsign.Scripting;

/// <summary>APIs that Code Mode scripts may not call. A guardrail against accidents, not a security sandbox.</summary>
public static class ScriptPolicy
{
    /// <summary>
    /// Fully qualified types or members that would show UI, save, close or open documents, start processes,
    /// or block the Revit thread. Revit names are plain strings: this project does not reference the Revit API.
    /// </summary>
    public static IReadOnlyList<string> DeniedSymbols
    {
        get;
    } =
    [
        "Autodesk.Revit.UI.TaskDialog",
        "Autodesk.Revit.DB.Document.Save",
        "Autodesk.Revit.DB.Document.SaveAs",
        "Autodesk.Revit.DB.Document.Close",
        "Autodesk.Revit.DB.Document.SynchronizeWithCentral",
        "Autodesk.Revit.DB.Document.ReloadLatest",
        "Autodesk.Revit.UI.UIDocument.SaveAndClose",
        "Autodesk.Revit.UI.UIDocument.PromptForFamilyInstancePlacement",
        "Autodesk.Revit.UI.UIDocument.PostRequestForElementTypePlacement",
        "Autodesk.Revit.UI.Selection.Selection.PickBox",
        "Autodesk.Revit.UI.Selection.Selection.PickObject",
        "Autodesk.Revit.UI.Selection.Selection.PickObjects",
        "Autodesk.Revit.UI.Selection.Selection.PickPoint",
        "Autodesk.Revit.UI.Selection.Selection.PickElementsByRectangle",
        "Autodesk.Revit.UI.UIApplication.OpenAndActivateDocument",
        "Autodesk.Revit.UI.UIApplication.PostCommand",
        "Autodesk.Revit.ApplicationServices.Application.OpenDocumentFile",
        "System.Diagnostics.Process",
        "System.Threading.Thread.Sleep",
        "System.Windows.MessageBox",
        "System.Windows.Forms.MessageBox",
        "Microsoft.VisualBasic.Interaction.MsgBox",
        "Microsoft.VisualBasic.Interaction.InputBox"
    ];
}
