using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>The printers of this Mac, each with a test print.</summary>
internal sealed class PrintersPage : UserControl
{
    private readonly StackPanel _list = new();
    private readonly Border _group;
    private readonly StackPanel _empty;
    private readonly TextBlock _problem = Ui.Label("", 12, FontWeight.Normal, Ui.Muted);
    private readonly Button _settings = Ui.Button("Printers & Scanners Settings…", OpenSettings);
    private List<(string Name, bool? Ready, bool Default)> _shown = [];

    public PrintersPage(Action refresh)
    {
        Tools = Ui.IconButton(Ui.Refresh, "Refresh", refresh);
        _group = Ui.Surface(_list);
        _empty = Ui.Empty(Ui.Printer, "#5E5CE6", "No Printers", "Add a printer in System Settings. It appears here by itself.", Ui.Button("Open Printers & Scanners…", OpenSettings, accent: true));
        _settings.HorizontalAlignment = HorizontalAlignment.Right;
        _problem.IsVisible = _empty.IsVisible = _group.IsVisible = _settings.IsVisible = false;
        Content = new Panel { Children = { Ui.Scroll(_group, _problem, _settings), _empty } };
    }

    public Control Tools { get; }

    private static void OpenSettings() => Shell.Open("x-apple.systempreferences:com.apple.Print-Scan-Settings.extension");

    /// <summary>Returns what the Overview shows.</summary>
    public (PillKind Kind, string Value, string Detail) Apply(StatusSnapshot s, string? defaultPrinter)
    {
        var rows = s.Printers!.Select(p => (p.Name, Ready: p.VisibleToService, Default: string.Equals(p.Name, defaultPrinter, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(p => p.Default).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (!rows.SequenceEqual(_shown)) // keeps the scroll position and a running test print
        {
            _shown = rows;
            Ui.Fill(_list, rows.Select(p => Row(p.Name, p.Ready, p.Default)));
        }
        _empty.IsVisible = rows.Count == 0;
        _group.IsVisible = _settings.IsVisible = rows.Count > 0;
        (_problem.Text, _problem.IsVisible) = (s.PrinterProblem, s.PrinterProblem is not null && rows.Count > 0);

        var ready = rows.Count(p => p.Ready == true);
        var first = rows.Find(p => p.Default).Name;
        return ready > 0 ? (PillKind.Good, $"{ready} ready", first is null ? "No default printer" : "Default: " + first)
            : rows.Count > 0 ? (PillKind.Warn, "Unknown", "The background service is not reachable")
            : (PillKind.Bad, "None", "Add one in System Settings");
    }

    private Border Row(string name, bool? ready, bool isDefault)
    {
        var state = ready == true ? "Ready" : "Unknown: the background service is not reachable";
        var dot = Ui.Dot(7).With(Avalonia.Controls.Shapes.Shape.FillProperty, ready == true ? Ui.GoodDot : Ui.WarnDot);
        var text = Ui.Column(2, Ui.Label(name, 13, FontWeight.Medium).OneLine(), Ui.Row(6, dot, Ui.Label(isDefault ? "Default printer" : state, 12, FontWeight.Normal, Ui.Muted)));
        var test = Ui.Button("Test Print", () => { });
        test.MinWidth = 92;
        test.HorizontalContentAlignment = HorizontalAlignment.Center;
        Avalonia.Automation.AutomationProperties.SetName(test, "Test Print on " + name);
        test.Click += async (_, _) => await TestPrintAsync(name, test);
        return Ui.Line2(Ui.Row(12, Ui.Tile(Ui.Printer, "#5E5CE6", 30), text), test, 58);
    }

    private async Task TestPrintAsync(string printer, Button button)
    {
        (button.Content, button.IsEnabled) = ("Sending…", false);
        try
        {
            await Task.Run(() => TestPage.Print(printer));
            TrayLog.Info($"Test page sent to {printer}");
            button.Content = "Sent ✓";
            await Task.Delay(2500);
        }
        catch (IOException ex)
        {
            TrayLog.Error($"Test page on {printer} failed", ex);
            await Dialog.ShowAsync(TopLevel.GetTopLevel(this) as Window, $"Could not print to {printer}", ex.Message, warning: true);
        }
        finally
        {
            (button.Content, button.IsEnabled) = ("Test Print", true);
        }
    }
}
