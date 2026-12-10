using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Dreamsign.Contracts;
using Dreamsign.Desktop;
using Xunit;

namespace Dreamsign.Tests;

public sealed class DesktopTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ConnectionIsDisabledUntilAProjectAndServerAreReady(bool targetSelected, bool serverInstalled)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new ControlPanelWindow(
                    () => new("Projet exemple", @"C:\Projects\Exemple.rvt", "Projet exemple", true, targetSelected,
                        "Aucun échange reçu", @"C:\Users\Utilisateur\AppData\Local\DreamsignRevitMCP",
                        serverInstalled ? @"C:\Tools\Dreamsign.Revit.Mcp.exe" : null),
                    () => throw new InvalidOperationException("Selection must remain explicit"),
                    (_, _) => throw new InvalidOperationException("Connection must remain disabled"));
                window.Left = -10000;
                window.Top = -10000;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    Assert.False(FindButton(window, "Configurer la connexion").IsEnabled);
                }
                finally { window.Close(); window.Dispatcher.InvokeShutdown(); }
            }
            catch (Exception error) { failure = error; }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "WPF test timed out");
        Assert.Null(failure);
    }

    [Fact]
    public void MultiDocumentSelectionRequiresAnExplicitClickAndTwoFiles()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var first = new BridgeTarget("Dreamsign_MCP_Project", @"C:\Tests\Dreamsign_MCP_Project.rvt", 7);
                var second = new BridgeTarget("Dreamsign_MCP_Family", @"C:\Tests\Dreamsign_MCP_Family.rfa", 7);
                IReadOnlyList<BridgeTarget> selected = [first];
                var window = new ControlPanelWindow(
                    () => new(first.Document, first.Path, first.Document, true, true, "Aucun échange reçu", @"C:\Tests",
                        @"C:\Tools\Dreamsign.Revit.Mcp.exe", [first, second], selected, selected.Count > 1, selected.Count > 1),
                    () => selected = [first], (_, _) => { }, files => selected = files);
                window.Left = -10000;
                window.Top = -10000;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                try
                {
                    window.Show();
                    var mode = (Expander)window.FindName("MultiDocumentSettings");
                    mode.IsExpanded = true;
                    window.UpdateLayout();
                    var choices = (ListBox)window.FindName("DocumentChoices");
                    var apply = (Button)window.FindName("UseMultipleDocumentsButton");
                    Assert.False(apply.IsEnabled);
                    choices.SelectedItems.Add(second);
                    Assert.True(apply.IsEnabled);
                    Assert.Single(selected);
                    apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(new[] { first, second }, selected);
                    Assert.Contains("Mode multidocument actif", ((TextBlock)window.FindName("TargetText")).Text);
                    var preview = Environment.GetEnvironmentVariable("DREAMSIGN_UI_PREVIEW");
                    if (preview is not null)
                    {
                        Capture(window, Path.ChangeExtension(preview, ".multi.png"));
                        window.Width = window.MinWidth;
                        window.Height = window.MinHeight;
                        window.UpdateLayout();
                        apply.BringIntoView();
                        window.UpdateLayout();
                        Capture(window, Path.ChangeExtension(preview, ".multi-compact.png"));
                    }
                    var single = (Button)window.FindName("UseProjectButton");
                    single.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Single(selected);
                    Assert.False(mode.IsExpanded);
                }
                finally { window.Close(); window.Dispatcher.InvokeShutdown(); }
            }
            catch (Exception error) { failure = error; }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "WPF test timed out");
        Assert.Null(failure);
    }

    [Fact]
    public void PanelSelectsOnlyOnClickAndConfiguresChosenClient()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                bool selected = false, connected = false;
                var window = new ControlPanelWindow(
                    () => new("Famille exemple", @"C:\Families\Exemple.rfa", selected ? "Famille exemple" : "Aucun document sélectionné", true, selected,
                        "Aucun échange reçu", @"C:\Users\Utilisateur\AppData\Local\DreamsignRevitMCP", @"C:\Tools\Dreamsign.Revit.Mcp.exe"),
                    () => selected = true,
                    (client, profile) => { Assert.Equal(DesktopClient.Cursor, client); Assert.Equal("modeling", profile); connected = true; });
                window.Left = -10000;
                window.Top = -10000;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    Assert.False(selected);
                    Assert.False(connected);
                    var preview = Environment.GetEnvironmentVariable("DREAMSIGN_UI_PREVIEW");
                    if (preview is not null)
                    {
                        Capture(window, preview);
                    }
                    var button = (Button)window.FindName("UseProjectButton");
                    Assert.True(button.IsEnabled);
                    Assert.Equal("Utiliser ce document", button.Content);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(selected);
                    Assert.Contains("Ce document est la cible", ((TextBlock)window.FindName("TargetText")).Text);
                    var choice = (ComboBox)window.FindName("ClientChoice");
                    choice.SelectedIndex = 2;
                    choice.IsDropDownOpen = true;
                    window.UpdateLayout();
                    var popup = (System.Windows.Controls.Primitives.Popup)choice.Template.FindName("PART_Popup", choice);
                    Assert.True(popup.IsOpen);
                    Assert.True(popup.Child.RenderSize.Width >= choice.ActualWidth);
                    if (preview is not null)
                        Capture(window, Path.ChangeExtension(preview, ".dropdown.png"), (FrameworkElement)popup.Child);
                    choice.IsDropDownOpen = false;
                    var connect = FindButton(window, "Configurer la connexion");
                    Assert.True(connect.IsEnabled);
                    connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(connected);
                    if (preview is not null)
                    {
                        Capture(window, Path.ChangeExtension(preview, ".ready.png"));
                        window.Width = 600;
                        window.Height = 600;
                        window.UpdateLayout();
                        Assert.True(FindButton(window, "Terminer").IsVisible);
                        Capture(window, Path.ChangeExtension(preview, ".compact.png"));
                        ((Expander)window.FindName("AdvancedSettings")).IsExpanded = true;
                        window.UpdateLayout();
                        Assert.True(FindButton(window, "Copier la configuration pour un autre client").IsVisible);
                    }
                }
                finally { window.Close(); window.Dispatcher.InvokeShutdown(); }
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "WPF test timed out");
        Assert.Null(failure);
    }
    private static Button FindButton(DependencyObject root, string label)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button button && button.Content?.ToString() == label)
                return button;
            try
            {
                return FindButton(child, label);
            }
            catch (InvalidOperationException) { }
        }
        throw new InvalidOperationException("Button not found");
    }
    private static void Capture(Window window, string path, FrameworkElement? element = null)
    {
        var content = element ?? (FrameworkElement)window.Content;
        content.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
