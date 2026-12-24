using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>Version, updates and uninstall.</summary>
internal sealed class AboutPage : UserControl
{
    private readonly Button _update;
    private readonly ProgressBar _progress = new() { Width = 220, Height = 6, MinWidth = 0, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _state = Ui.Label("", 12, FontWeight.Normal, Ui.Muted).Digits();

    public AboutPage(Action checkForUpdates, Action uninstall)
    {
        _update = Ui.Button("Check for Updates…", checkForUpdates, accent: true);
        _state.IsVisible = false;
        var top = Ui.Column(6, Ui.Logo(104), Ui.Label(AppInfo.ProductName, 22, FontWeight.SemiBold), Ui.Label("Version " + AppInfo.Version, 13, FontWeight.Normal, Ui.Muted), _update, _progress, _state);
        _update.Margin = new Thickness(0, 10, 0, 4);
        foreach (var c in top.Children) c.HorizontalAlignment = HorizontalAlignment.Center;
        var note = Ui.Label("Closing the window or quitting the app does not stop printing. The background service keeps working for FreightDesk Online.", 12, FontWeight.Normal, Ui.Muted);
        note.Margin = new Thickness(2, -6, 2, 0);
        Content = Ui.Scroll(top, Ui.Group(
            Ui.Line2(Ui.Label("Website"), Ui.Link("freightdesk.online", () => Shell.Open("https://freightdesk.online"))),
            Ui.Line2(Ui.Label("Publisher"), Ui.Label("Eniture Technology", 13, FontWeight.Normal, Ui.Muted)),
            Ui.Line2(Ui.Label("Log files"), Ui.Button("Show in Finder", () => Shell.Open(LogReader.ServiceFolder))),
            Ui.Line2(Ui.Label("Remove from this Mac"), Ui.Button("Uninstall…", uninstall))), note);
    }

    /// <summary>Shows what the update is doing; a progress of null hides the bar.</summary>
    public void ShowUpdate(string? text, int? progress, bool busy)
    {
        (_state.Text, _state.IsVisible) = (text, text is not null);
        (_progress.Value, _progress.IsVisible) = (progress ?? 0, progress is not null);
        _update.IsEnabled = !busy;
    }
}
