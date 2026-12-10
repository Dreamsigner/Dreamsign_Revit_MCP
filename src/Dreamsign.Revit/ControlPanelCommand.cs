using System;
using System.IO;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Dreamsign.Contracts;
using Dreamsign.Desktop;

namespace AstraRevitBridge
{
    [Transaction(TransactionMode.Manual)]
    public sealed class ControlPanelCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var ui = commandData.Application;
                var directory = LocalSettings.DefaultDirectory;
                PanelState Read()
                {
                    var document = ui.ActiveUIDocument?.Document;
                    var path = document?.PathName ?? "";
                    bool valid = document != null && StateStore.IsSupportedDocumentPath(path);
                    BridgeTarget target = null;
                    var store = new StateStore(directory);
                    if (File.Exists(store.StatePath))
                        target = store.Target;
                    bool same = valid && target != null && target.Document == document.Title &&
                        (!target.Pid.HasValue || target.Pid.Value == Environment.ProcessId) &&
                        string.Equals(Path.GetFullPath(target.Path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
                    var contact = App.LastContactUtc;
                    return new PanelState(document?.Title ?? "Aucun document ouvert", path, target?.Document ?? "Aucun document sélectionné",
                        valid, same, contact.HasValue ? contact.Value.ToLocalTime().ToString("dd/MM HH:mm:ss") : "Aucun échange reçu",
                        directory, LocalSettings.InstalledServer(directory));
                }
                void Select()
                {
                    var document = ui.ActiveUIDocument?.Document;
                    if (document == null)
                        throw new ArgumentException("Ouvrez un document Revit.");
                    new StateStore(directory).SelectDocument(document.Title, document.PathName, Environment.ProcessId);
                }
                void InstallSkill()
                {
                    var executable = LocalSettings.InstalledServer(directory) ?? throw new InvalidOperationException("Relancez l’installateur pour installer le serveur.");
                    var result = SkillInstallation.Run(null, null, executable, Environment.GetEnvironmentVariable,
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                    if (result["success"]?.GetValue<bool>() != true)
                        throw new InvalidOperationException(result["message"]?.GetValue<string>() ?? "Installation du guide impossible.");
                }
                var window = new ControlPanelWindow(Read, Select, InstallSkill);
                new WindowInteropHelper(window).Owner = ui.MainWindowHandle;
                window.ShowDialog();
                return Result.Succeeded;
            }
            catch (Exception error) { message = error.Message; return Result.Failed; }
        }
    }
}
