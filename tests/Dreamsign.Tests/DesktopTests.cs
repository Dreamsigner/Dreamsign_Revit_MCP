using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Dreamsign.Desktop;
using Xunit;

namespace Dreamsign.Tests;

public sealed class DesktopTests
{
    [Fact]
    public void SkillInstallationIsDisabledWithoutAnInstalledServer()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new ControlPanelWindow(
                    () => new("Projet exemple", @"C:\Projects\Exemple.rvt", "Projet exemple", true, true,
                        "Aucun échange reçu", @"C:\Users\Utilisateur\AppData\Local\DreamsignRevitMCP",
                        null),
                    () => throw new InvalidOperationException("Selection must remain explicit"),
                    () => throw new InvalidOperationException("Skill installation must remain disabled"));
                window.Left = -10000;
                window.Top = -10000;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    Assert.False(FindButton(window, SkillButton).IsEnabled);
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
    public void PanelSelectsOnlyOnClickAndInstallsTheSkill()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                bool selected = false, installed = false;
                var window = new ControlPanelWindow(
                    () => new("Famille exemple", @"C:\Families\Exemple.rfa", selected ? "Famille exemple" : "Aucun document sélectionné", true, selected,
                        "Aucun échange reçu", @"C:\Users\Utilisateur\AppData\Local\DreamsignRevitMCP", @"C:\Tools\Dreamsign.Revit.Mcp.exe"),
                    () => selected = true,
                    () => installed = true);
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
                    Assert.False(installed);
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
                    var install = FindButton(window, SkillButton);
                    Assert.True(install.IsEnabled);
                    install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(installed);
                    Assert.Contains("Guide installé", ((TextBlock)window.FindName("FeedbackText")).Text);
                    if (preview is not null)
                    {
                        Capture(window, Path.ChangeExtension(preview, ".ready.png"));
                        window.Width = 600;
                        window.Height = 600;
                        window.UpdateLayout();
                        Assert.True(FindButton(window, "Terminer").IsVisible);
                        Capture(window, Path.ChangeExtension(preview, ".compact.png"));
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
    private const string SkillButton = "Installer le guide de l’assistant";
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
