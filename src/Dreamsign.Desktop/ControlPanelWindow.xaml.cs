using System.Windows;
using Dreamsign.Contracts;

namespace Dreamsign.Desktop;

public sealed record PanelState(string ActiveProject, string ActivePath, string TargetProject, bool CanSelect, bool IsTarget,
    string LastContact, string DataDirectory, string? ServerExecutable);

public partial class ControlPanelWindow : Window
{
    private readonly Func<PanelState> read;
    private readonly Action select;
    private readonly Action installSkill;
    private PanelState state = null!;
    public ControlPanelWindow(Func<PanelState> read, Action select, Action installSkill)
    {
        InitializeComponent();
        this.read = read;
        this.select = select;
        this.installSkill = installSkill;
        Refresh();
        if (!state.CanSelect)
            FeedbackText.Text = "Ouvrez un document Revit enregistré pour commencer.";
        else if (state.ServerExecutable is null)
            FeedbackText.Text = "Le serveur installé est introuvable. Relancez l’installateur.";
        else if (state.IsTarget)
            FeedbackText.Text = "Installez le guide de l’assistant, puis demandez-lui de lire le document.";
    }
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
        UseProjectButton.ToolTip = state.CanSelect ? "Autoriser l’assistant à utiliser ce document." : "Ouvrez un document Revit enregistré.";
        TargetText.Text = state.IsTarget ? "✓ Ce document est la cible de l’assistant." : "Cible actuelle : " + state.TargetProject;
        TargetBadgeText.Text = state.IsTarget ? "Document autorisé" : "À sélectionner";
        TargetBadge.Background = (System.Windows.Media.Brush)FindResource(state.IsTarget ? "AccentTint" : "Canvas");
        TargetBadgeText.Foreground = (System.Windows.Media.Brush)FindResource(state.IsTarget ? "Accent" : "MutedInk");
        InstallSkillButton.IsEnabled = state.ServerExecutable is not null;
        UseProjectButton.Style = state.IsTarget ? (Style)FindResource(typeof(System.Windows.Controls.Button)) : (Style)FindResource("PrimaryButton");
        InstallSkillButton.Style = state.IsTarget ? (Style)FindResource("PrimaryButton") : (Style)FindResource(typeof(System.Windows.Controls.Button));
        InstallSkillButton.ToolTip = state.ServerExecutable is null ? "Le serveur est introuvable. Relancez l’installateur."
            : "Installer ou mettre à jour le guide pour Claude Code et Codex.";
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(InstallSkillButton, true);
        ContactText.Text = "Dernier contact : " + state.LastContact;
        StorageText.Text = "Données de cet utilisateur : " + state.DataDirectory;
    }
    private void Run(Action action)
    {
        try
        {
            action();
            Refresh();
        }
        catch (Exception error) when (error is not OutOfMemoryException) { FeedbackText.Text = "Action interrompue : " + error.Message; }
    }
    private void SelectProject(object sender, RoutedEventArgs args) => Run(() =>
    {
        select();
        FeedbackText.Text = "Document autorisé.";
    });
    private void InstallSkill(object sender, RoutedEventArgs args) => Run(() =>
    {
        installSkill();
        FeedbackText.Text = "Guide installé pour Claude Code et Codex. Ouvrez une nouvelle session de l’assistant pour le charger.";
    });
    private void Diagnose(object sender, RoutedEventArgs args) => Run(() =>
    {
        Refresh();
        FeedbackText.Text = !state.CanSelect ? "Le document actif doit être un fichier Revit enregistré."
            : state.ServerExecutable is null ? "Le serveur installé est introuvable. Relancez l’installateur."
            : !state.IsTarget ? "Le bridge fonctionne. Cliquez sur « Utiliser ce document » pour autoriser ce fichier."
            : "Le bridge est chargé, le serveur est installé et ce document est ciblé. Le dernier contact indique un échange passé, pas une connexion permanente.";
    });
}
