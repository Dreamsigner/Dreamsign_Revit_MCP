using System.Text.Json.Nodes;
using System.Windows;
using Dreamsign.Contracts;

namespace Dreamsign.Desktop;

public sealed record PanelState(string ActiveProject, string ActivePath, string TargetProject, bool CanSelect, bool IsTarget,
    string LastContact, string DataDirectory, string? ServerExecutable,
    IReadOnlyList<BridgeTarget>? OpenDocuments = null, IReadOnlyList<BridgeTarget>? AuthorizedDocuments = null,
    bool IsMultiDocument = false, bool IsMultiDocumentWindow = false);

public partial class ControlPanelWindow : Window
{
    private readonly Func<PanelState> read;
    private readonly Action select;
    private readonly Action<DesktopClient, string> connect;
    private readonly Action<IReadOnlyList<BridgeTarget>>? selectMultiple;
    private PanelState state = null!;
    public ControlPanelWindow(Func<PanelState> read, Action select, Action<DesktopClient, string> connect,
        Action<IReadOnlyList<BridgeTarget>>? selectMultiple = null)
    {
        InitializeComponent();
        this.read = read;
        this.select = select;
        this.connect = connect;
        this.selectMultiple = selectMultiple;
        DocumentChoices.SelectionChanged += (_, _) => UseMultipleDocumentsButton.IsEnabled = DocumentChoices.SelectedItems.Count >= 2;
        Refresh();
        RefreshDocumentChoices();
        if (!state.CanSelect)
            FeedbackText.Text = "Ouvrez un document Revit enregistré pour commencer.";
        else if (state.ServerExecutable is null)
            FeedbackText.Text = "Le serveur installé est introuvable. Relancez l’installateur.";
        else if (state.IsTarget)
            FeedbackText.Text = "Choisissez votre assistant, puis configurez la connexion.";
    }
    private string Profile => ProfileChoice.SelectedIndex switch { 0 => "inspection", 1 => "workflow", _ => "modeling" };
    private void ClosePanel(object sender, RoutedEventArgs args) => Close();
    private void Refresh()
    {
        state = read();
        BridgeStatus.Text = "Bridge chargé";
        VersionText.Text = "Dreamsign MCP · " + ToolCatalog.Version;
        ActiveProjectText.Text = state.ActiveProject;
        ActiveProjectText.ToolTip = state.ActiveProject;
        ActivePathText.Text = state.ActivePath;
        ActivePathText.ToolTip = state.ActivePath;
        UseProjectButton.IsEnabled = state.CanSelect;
        UseProjectButton.ToolTip = state.CanSelect ? "Autoriser le MCP à utiliser ce document." : "Ouvrez un document Revit enregistré.";
        TargetText.Text = state.IsMultiDocument
            ? !state.IsMultiDocumentWindow ? "Réactivez le mode multidocument pour cette fenêtre."
                : state.IsTarget ? "Mode multidocument actif. Cet onglet est autorisé."
                    : "Mode multidocument actif. Activez un onglet autorisé."
            : state.IsTarget ? "✓ Ce document est la cible du MCP." : "Cible actuelle : " + state.TargetProject;
        TargetHelp.Text = state.IsMultiDocument ? "Revenir au mode à un seul fichier." : "L’autorisation est liée au fichier sélectionné.";
        UseProjectButton.Content = state.IsMultiDocument ? "Utiliser uniquement ce document" : "Utiliser ce document";
        TargetBadgeText.Text = state.IsTarget ? "Document autorisé" : "À sélectionner";
        TargetBadge.Background = (System.Windows.Media.Brush)FindResource(state.IsTarget ? "AccentTint" : "Canvas");
        TargetBadgeText.Foreground = (System.Windows.Media.Brush)FindResource(state.IsTarget ? "Accent" : "MutedInk");
        ConnectButton.IsEnabled = state.IsTarget && state.ServerExecutable is not null;
        UseProjectButton.Style = state.IsTarget ? (Style)FindResource(typeof(System.Windows.Controls.Button)) : (Style)FindResource("PrimaryButton");
        ConnectButton.Style = state.IsTarget ? (Style)FindResource("PrimaryButton") : (Style)FindResource(typeof(System.Windows.Controls.Button));
        ConnectButton.ToolTip = state.ServerExecutable is null ? "Le serveur est introuvable. Relancez l’installateur."
            : !state.IsTarget ? "Choisissez d’abord le document de travail." : "Sauvegarder et configurer cet assistant.";
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(ConnectButton, true);
        ContactText.Text = "Dernier contact : " + state.LastContact;
        StorageText.Text = "Données de cet utilisateur : " + state.DataDirectory;
    }

    private void RefreshDocumentChoices()
    {
        if (selectMultiple is null)
            return;
        MultiDocumentSettings.Visibility = Visibility.Visible;
        DocumentChoices.ItemsSource = state.OpenDocuments;
        DocumentChoices.SelectedItems.Clear();
        foreach (var document in state.OpenDocuments ?? [])
            if (state.AuthorizedDocuments?.Any(document.MatchesDocument) == true)
                DocumentChoices.SelectedItems.Add(document);
        MultiDocumentSettings.IsExpanded = state.IsMultiDocument;
    }
    private void Run(Action action, bool refreshChoices = false)
    {
        try
        {
            action();
            Refresh();
            if (refreshChoices)
                RefreshDocumentChoices();
        }
        catch (Exception error) when (error is not OutOfMemoryException) { FeedbackText.Text = "Action interrompue : " + error.Message; }
    }
    private void SelectProject(object sender, RoutedEventArgs args) => Run(() =>
    {
        select();
        FeedbackText.Text = "Document autorisé.";
    }, refreshChoices: true);
    private void SelectMultipleDocuments(object sender, RoutedEventArgs args) => Run(() =>
    {
        selectMultiple!(DocumentChoices.SelectedItems.Cast<BridgeTarget>().ToArray());
        FeedbackText.Text = "Mode multidocument activé. Choisissez un onglet autorisé dans Revit.";
    }, refreshChoices: true);
    private void ConnectClient(object sender, RoutedEventArgs args) => Run(() =>
    {
        connect((DesktopClient)ClientChoice.SelectedIndex, Profile);
        FeedbackText.Text = "Configuration enregistrée avec sauvegarde. Cliquez sur « Terminer », puis rechargez la connexion MCP dans votre assistant.";
    });
    private void Diagnose(object sender, RoutedEventArgs args) => Run(() =>
    {
        Refresh();
        FeedbackText.Text = !state.CanSelect ? "Le document actif doit être un fichier Revit enregistré."
            : state.ServerExecutable is null ? "Le serveur installé est introuvable. Relancez l’installateur."
            : !state.IsTarget ? TargetText.Text
            : "Le bridge est chargé, le serveur est installé et ce document est ciblé. Le dernier contact indique un échange passé, pas une connexion permanente.";
    });
    private void CopyConfiguration(object sender, RoutedEventArgs args) => Run(() =>
    {
        if (state.ServerExecutable is null)
            throw new InvalidOperationException("Installez d’abord le serveur.");
        var configuration = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                [ClientIntegration.EntryName] = new JsonObject
                {
                    ["command"] = state.ServerExecutable,
                    ["args"] = new JsonArray(ClientIntegration.Arguments(state.DataDirectory, Profile).Select(a => (JsonNode)JsonValue.Create(a)!).ToArray())
                }
            }
        };
        Clipboard.SetText(configuration.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        FeedbackText.Text = "Configuration copiée. Ajoutez-la à votre client compatible MCP.";
    });
}
