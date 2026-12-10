using System;
using System.IO;
using System.Linq;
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
                var store = new StateStore(directory);
                int pid = Environment.ProcessId;
                PanelState Read()
                {
                    var document = ui.ActiveUIDocument?.Document;
                    var path = document?.PathName ?? "";
                    bool valid = document != null && StateStore.IsSupportedDocumentPath(path);
                    var saved = File.Exists(store.StatePath) ? store.Read() : null;
                    var target = saved == null ? null : BridgeTarget.FromJson(saved["target"].AsObject());
                    var multiple = saved == null ? Array.Empty<BridgeTarget>() : StateStore.MultipleDocuments(saved);
                    bool multiDocument = multiple.Length > 0;
                    var authorized = multiDocument ? multiple : target != null ? new[] { target } : Array.Empty<BridgeTarget>();
                    bool same = valid && authorized.Any(item => (!item.Pid.HasValue || item.Pid == pid) && item.MatchesDocument(document.Title, path));
                    var open = ui.Application.Documents.Cast<Document>()
                        .Where(item => !item.IsLinked && StateStore.IsSupportedDocumentPath(item.PathName))
                        .Select(item => new BridgeTarget(item.Title, Path.GetFullPath(item.PathName), pid))
                        .OrderBy(item => item.Document, StringComparer.CurrentCultureIgnoreCase)
                        .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    var contact = App.LastContactUtc;
                    return new PanelState(document?.Title ?? "Aucun document ouvert", path, target?.Document ?? "Aucun document sélectionné",
                        valid, same, contact.HasValue ? contact.Value.ToLocalTime().ToString("dd/MM HH:mm:ss") : "Aucun échange reçu",
                        directory, LocalSettings.InstalledServer(directory), open, authorized, multiDocument, multiDocument && multiple[0].Pid == pid);
                }
                void Select()
                {
                    var document = ui.ActiveUIDocument?.Document;
                    if (document == null)
                        throw new ArgumentException("Ouvrez un document Revit.");
                    store.SelectDocument(document.Title, document.PathName, pid);
                }
                void Connect(DesktopClient client, string profile)
                {
                    var executable = LocalSettings.InstalledServer(directory) ?? throw new InvalidOperationException("Relancez l’installateur pour installer le serveur.");
                    ClientIntegration.Configure(client, ClientIntegration.ConfigurationPath(client), executable, directory, profile);
                }
                var window = new ControlPanelWindow(Read, Select, Connect, store.SelectMultipleDocuments);
                new WindowInteropHelper(window).Owner = ui.MainWindowHandle;
                window.ShowDialog();
                return Result.Succeeded;
            }
            catch (Exception error) { message = error.Message; return Result.Failed; }
        }
    }
}
