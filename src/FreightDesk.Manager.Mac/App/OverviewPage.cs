using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>Is everything working? One clear answer, then printers, scale and today's activity.</summary>
internal sealed class OverviewPage : UserControl
{
    private readonly TextBlock _heading = Ui.Label("Checking…", 20, FontWeight.SemiBold), _detail = Ui.Label("", 13, FontWeight.Normal, Ui.Muted);
    private readonly Border _badge = new() { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(2.5), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Button _start;
    private readonly BigTile _printers, _scale;
    private readonly TextBlock _prints = Value(), _queue = Value(), _pages = Value(), _uptime = Value();

    public OverviewPage(Action<int> open, Action start)
    {
        _start = Ui.Button("Start", start, accent: true);
        _start.IsVisible = false;
        _badge.With(Border.BorderBrushProperty, Ui.Card).With(Border.BackgroundProperty, Ui.Muted);
        var logo = new Panel { Width = 60, Height = 58, Children = { Ui.Logo(60), _badge } };
        var status = Ui.Row(14, logo, Ui.Column(3, _heading, _detail));

        _printers = new BigTile("Printers", Ui.Tile(Ui.Printer, "#5E5CE6", 28), () => open(1));
        _scale = new BigTile("Scale", Ui.Tile(Ui.Scale, "#FF9500", 28), () => open(2));
        var tiles = new UniformGrid { Columns = 2, ColumnSpacing = 14, Children = { _printers, _scale } };

        Content = Ui.Scroll(Ui.Surface(Ui.Line2(status, _start, 92)), tiles, Ui.Heading("Activity"), Ui.Group(
            Ui.Line2(Ui.Label("Printed today"), _prints), Ui.Line2(Ui.Label("Waiting to print"), _queue),
            Ui.Line2(Ui.Label("FreightDesk Online pages connected"), _pages), Ui.Line2(Ui.Label("Running for"), _uptime)));
    }

    private static TextBlock Value() => Ui.Label("–", 13, FontWeight.Normal, Ui.Muted).Digits();

    public void Apply(StatusSnapshot s)
    {
        var kind = StatusText.Health(s);
        (_heading.Text, _detail.Text) = kind == PillKind.Good
            ? ("Ready", "FreightDesk Online can print and read scales on this Mac.")
            : s.Service == ServiceState.Running
                ? ("Needs Attention", s.HealthProblem ?? $"Port {AppInfo.Port} is not open yet. See Logs.")
                : s.Service switch
                {
                    ServiceState.Starting => ("Starting…", "Right after installing, this can take half a minute."),
                    ServiceState.Stopped => ("Stopped", "FreightDesk Online cannot print until the background service runs."),
                    ServiceState.NotInstalled => ("Not Installed", "Install FreightDesk Manager again to repair the background service."),
                    _ => ("Checking…", "Asking the background service."),
                };
        _badge.With(Border.BackgroundProperty, Ui.DotColor(kind));
        ToolTip.SetTip(_badge, StatusText.Listening(s));
        _start.IsVisible = s.Service == ServiceState.Stopped;
        var h = s.Health;
        string N(int? n) => n?.ToString(CultureInfo.CurrentCulture) ?? "–";
        (_prints.Text, _queue.Text, _pages.Text, _uptime.Text) = (N(h?.PrintsToday), N(h?.QueueDepth), N(h?.Connections), h is null ? "–" : AppInfo.FormatUptime(h.UptimeSeconds));
    }

    public void ShowPrinters(PillKind kind, string value, string detail) => _printers.Set(kind, value, detail);

    public void ShowScale(PillKind kind, string value, string detail) => _scale.Set(kind, value, detail);

    /// <summary>A large clickable card with one value.</summary>
    private sealed class BigTile : Button
    {
        private readonly TextBlock _value = Ui.Label("…", 24, FontWeight.SemiBold, Ui.Muted).Digits().OneLine(), _detail = Ui.Label("", 12, FontWeight.Normal, Ui.Muted).OneLine();
        private readonly string _title;

        public BigTile(string title, Control icon, Action click)
        {
            _title = title;
            Theme = Ui.Flat(10, Ui.Card);
            this.With(BorderBrushProperty, Ui.Line);
            BorderThickness = new Thickness(1);
            Padding = new Thickness(14, 12);
            HorizontalAlignment = HorizontalAlignment.Stretch;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            var chevron = Ui.Icon(Ui.Chevron, 12, Ui.Muted, 2);
            DockPanel.SetDock(chevron, Dock.Right);
            Content = new StackPanel { Spacing = 10, Children = { new DockPanel { Children = { chevron, Ui.Row(10, icon, Ui.Label(title, 13, FontWeight.Medium)) } }, new StackPanel { Spacing = 1, Children = { _value, _detail } } } };
            Click += (_, _) => click();
        }

        public void Set(PillKind kind, string value, string detail)
        {
            if (_value.Text == value && _detail.Text == detail) return;
            (_value.Text, _detail.Text) = (value, detail);
            _value.With(TextBlock.ForegroundProperty, kind is PillKind.Bad or PillKind.Warn ? Ui.TextColor(kind) : kind == PillKind.Good ? Ui.Text : Ui.Muted);
            AutomationProperties.SetName(this, $"{_title}: {value}. {detail}");
        }
    }
}
