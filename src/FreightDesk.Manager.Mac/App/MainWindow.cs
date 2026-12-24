using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FreightDesk.Manager.Mac.Native;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>The window: a sidebar with Overview, Printers, Scales, Logs and About, laid out like System Settings.</summary>
internal sealed class MainWindow : Window
{
    private sealed record NavItem(string Title, string Icon, string Color, Control Page, Control? Tools);

    private const double TitleBar = 52;
    private readonly OverviewPage _overview;
    private readonly PrintersPage _printers;
    private readonly ScalesPage _scales = new();
    private readonly LogsPage _logs = new();
    private readonly AboutPage _about;
    private readonly List<NavItem> _items;
    private readonly ListBox _nav;
    private readonly Border _sidebar;
    private readonly TextBlock _title = Ui.Label("", 15, FontWeight.SemiBold);
    private readonly ContentControl _tools = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Ellipse _dot = Ui.Dot();
    private readonly TextBlock _state = Ui.Label("Checking…", 12, FontWeight.Medium);
    private readonly Border _footer, _updateCard;
    private readonly TextBlock _updateText = Ui.Label("", 12, FontWeight.Medium);
    private StatusSnapshot? _last;
    private bool _styled;

    /// <summary>Off while drawing sample pictures.</summary>
    internal static bool Live { get; set; } = true;

    public MainWindow()
    {
        Title = AppInfo.ProductName;
        (Width, Height, MinWidth, MinHeight) = (900, 620, 740, 480);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = TitleBar;
        TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.None];
        Background = Brushes.Transparent;

        _overview = new OverviewPage(Select, () => StartRequested?.Invoke());
        _printers = new PrintersPage(() => RefreshRequested?.Invoke());
        _about = new AboutPage(() => CheckForUpdatesRequested?.Invoke(), () => UninstallRequested?.Invoke());
        _items =
        [
            new("Overview", Ui.Gauge, "#0A84FF", _overview, null), new("Printers", Ui.Printer, "#5E5CE6", _printers, _printers.Tools), new("Scales", Ui.Scale, "#FF9500", _scales, null),
            new("Logs", Ui.Lines, "#34C759", _logs, _logs.Tools), new("About", Ui.Info, "#30B0C7", _about, null),
        ];

        _nav = new ListBox
        {
            ItemsSource = _items, Background = Brushes.Transparent, BorderThickness = default, Padding = default, Margin = new Thickness(10, 0), ItemContainerTheme = Ui.ListRow(32, 7, new Thickness(0, 1), new Thickness(8, 0)),
            ItemTemplate = new FuncDataTemplate<NavItem>((i, _) => i is null ? null : Ui.Row(9, Ui.Tile(i.Icon, i.Color), Ui.Label(i.Title, 13, FontWeight.Normal, null))),
        };
        _nav.ContainerPrepared += (_, e) => AutomationProperties.SetName(e.Container, _items[e.Index].Title);
        _nav.SelectionChanged += (_, _) => ShowPage();

        var update = Ui.Button("Update…", () => CheckForUpdatesRequested?.Invoke(), accent: true);
        update.HorizontalAlignment = HorizontalAlignment.Stretch;
        update.HorizontalContentAlignment = HorizontalAlignment.Center;
        _updateCard = Ui.Surface(new StackPanel { Margin = new Thickness(12, 10), Spacing = 8, Children = { _updateText, update } });
        (_updateCard.Margin, _updateCard.IsVisible) = (new Thickness(10, 0, 10, 6), false);
        _dot.With(Shape.FillProperty, Ui.Muted);
        _footer = new Border { Padding = new Thickness(18, 8, 12, 14), Background = Brushes.Transparent, Child = Ui.Row(9, _dot, Ui.Column(0, _state, Ui.Label("Version " + AppInfo.Version, 11, FontWeight.Normal, Ui.Muted))) };

        var grip = Grip(new Border { Height = TitleBar, Background = Brushes.Transparent });
        DockPanel.SetDock(grip, Dock.Top);
        DockPanel.SetDock(_footer, Dock.Bottom);
        DockPanel.SetDock(_updateCard, Dock.Bottom);
        _sidebar = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = new DockPanel { Children = { grip, _footer, _updateCard, _nav } } }.With(Border.BorderBrushProperty, Ui.Line).With(Border.BackgroundProperty, Ui.SidebarSolid);

        _title.IsHitTestVisible = false;
        var bar = new Panel { Height = TitleBar, Children = { Grip(new Border { Background = Brushes.Transparent }), _title, _tools } };
        (_title.Margin, _tools.Margin) = (new Thickness(24, 0), new Thickness(24, 0, 16, 0));
        DockPanel.SetDock(bar, Dock.Top);
        var body = new Panel();
        foreach (var i in _items)
        {
            i.Page.IsVisible = false;
            body.Children.Add(i.Page);
        }
        var content = new Border { Child = new DockPanel { Children = { bar, body } } }.With(Border.BackgroundProperty, Ui.Window);
        Grid.SetColumn(content, 1);
        Content = new Grid { ColumnDefinitions = new ColumnDefinitions("212,*"), Children = { _sidebar, content } };

        _scales.Changed += (kind, value, detail) =>
        {
            _overview.ShowScale(kind, value, detail);
            WeightChanged?.Invoke();
        };
        Closing += (_, e) =>
        {
            if (AllowClose || e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown) return;
            e.Cancel = true;
            Hide();
        };
        ShowActive();
        _nav.SelectedIndex = 0;
    }

    public event Action? RefreshRequested;
    public event Action? CheckForUpdatesRequested;
    public event Action? StartRequested;
    public event Action? UninstallRequested;
    public event Action? WeightChanged;

    /// <summary>Lets the next close really close (Quit).</summary>
    public bool AllowClose { get; set; }

    internal LogsPage Logs => _logs;

    internal ScalesPage Scales => _scales;

    public string? WeightText => _scales.WeightText;

    protected override Type StyleKeyOverride => typeof(Window);

    public void Restore()
    {
        var wasHidden = !IsVisible;
        Desktop.ShowInDock(true);
        Show();
        if (!_styled)
        {
            _styled = true;
            Desktop.StyleWindow(this);
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!wasHidden || !OperatingSystem.IsMacOS())
        {
            ComeForward();
            return;
        }
        Desktop.StepBack();
        DispatcherTimer.RunOnce(ComeForward, TimeSpan.FromMilliseconds(200));
    }

    private void ComeForward()
    {
        if (!IsVisible) return; // closed again in the meantime
        Desktop.BringToFront();
        Activate();
    }

    public void Select(int index) => _nav.SelectedIndex = index;

    public void FindInLogs()
    {
        Select(3);
        _logs.FocusSearch();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (_items is null) return; // still in the constructor
        if (change.Property == IsActiveProperty) ShowActive();
        else if (change.Property == ActualTransparencyLevelProperty) _sidebar.With(Border.BackgroundProperty, ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur ? Ui.Sidebar : Ui.SidebarSolid);
        else if (change.Property == IsVisibleProperty)
        {
            if (!IsVisible) Desktop.ShowInDock(false);
            UpdateActivity();
        }
    }

    /// <summary>Like every Mac sidebar, the selection is coloured only while the window is in front.</summary>
    private void ShowActive()
    {
        this.TryFindResource(Ui.Accent, out var accent);
        Resources[Ui.Selection] = IsActive || !Live ? accent ?? Brushes.DodgerBlue : new SolidColorBrush(Color.Parse("#33808080"));
        if (IsActive || !Live) Resources[Ui.SelectionText] = Brushes.White;
        else Resources.Remove(Ui.SelectionText);
    }

    internal void AccentChanged() => ShowActive();

    private static Border Grip(Border b)
    {
        WindowDecorationProperties.SetElementRole(b, WindowDecorationsElementRole.TitleBar); // drags the window
        return b;
    }

    private void ShowPage()
    {
        if (_nav.SelectedItem is not NavItem current)
        {
            _nav.SelectedIndex = 0;
            return;
        }
        foreach (var i in _items) i.Page.IsVisible = i == current;
        (_title.Text, _tools.Content) = (current.Title, current.Tools);
        Ui.Appear(current.Page);
        UpdateActivity();
        if (current.Page == _printers && _last?.Printers is null) RefreshRequested?.Invoke();
    }

    // ------------------------------------------------------------------ data

    public void Apply(StatusSnapshot s, string? defaultPrinter)
    {
        var kind = StatusText.Health(s);
        _dot.With(Shape.FillProperty, Ui.DotColor(kind));
        _state.Text = kind == PillKind.Good ? "Running" : s.Service == ServiceState.Running ? "Needs Attention" : StatusText.Service(s.Service);
        ToolTip.SetTip(_footer, StatusText.Listening(s) + "\nUpdated " + s.At.ToString("T", CultureInfo.CurrentCulture));
        _overview.Apply(s);
        if (s.Printers is not null)
        {
            var (tile, value, detail) = _printers.Apply(s, defaultPrinter);
            _overview.ShowPrinters(tile, value, detail);
        }
        _last = s with { Printers = s.Printers ?? _last?.Printers };
        _scales.Apply(s);
        UpdateActivity();
    }

    /// <summary>Shows an available version in the sidebar and the download on the About page.</summary>
    public void ShowUpdate(string? version, string? state = null, int? progress = null, bool busy = false)
    {
        _updateCard.IsVisible = version is not null && !busy;
        _updateText.Text = $"Version {version} is available";
        _about.ShowUpdate(state, progress, busy);
    }

    private void UpdateActivity()
    {
        var page = _nav.SelectedIndex;
        _logs.SetActive(Live && IsVisible && page == 3);
        // While hidden, read on only when the service already knows a scale, so the menu bar can show the weight.
        _scales.SetActive(IsVisible ? page is 0 or 2 : _last?.Health?.Scales is { Count: > 0 });
    }
}
