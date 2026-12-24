using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>The status window: Overview, Printers, Scales, Logs and About, like the Windows app.</summary>
internal sealed class MainWindow : Window
{
    internal sealed record PortItem(string Port, string Name)
    {
        public override string ToString() => Name;
    }

    private readonly List<(Border Nav, Control Page)> _pages = [];
    private readonly Pill _overall = new();
    private readonly TextBlock _updated = Ui.Label("", 12, false, Ui.Muted);
    private readonly Tile _serviceTile = new(Ui.Info, "Service"), _printersTile = new(Ui.Printer, "Printers"), _scaleTile = new(Ui.Scale, "Scale");
    private readonly Button _start;
    private readonly TextBlock _problem = Ui.Label("", 13, false, Ui.Front(PillKind.Warn)), _printerProblem = Ui.Label("", 13, false, Ui.Muted), _scaleNote = Ui.Label("", 13, false, Ui.Muted);
    private readonly StackPanel _printers = new() { Spacing = 8 };
    private readonly ComboBox _port = new() { Width = 340, PlaceholderText = "No scale connected" };
    private readonly WeightDial _dial = new() { Height = 290 };
    private readonly Button _zero;
    private readonly LogsPage _logs = new();
    private readonly ScaleLiveReader _live = new();

    /// <summary>Off while drawing sample pictures.</summary>
    internal static bool Live { get; set; } = true;
    private StatusSnapshot? _last;
    private LiveWeight? _lastWeight;
    private decimal _zeroOffset;
    private string? _defaultPrinter;
    private int _page;

    public MainWindow()
    {
        Title = AppInfo.ProductName;
        (Width, Height, MinWidth, MinHeight) = (940, 640, 720, 520);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        Background = Ui.Window;

        _start = Ui.Button("Start service", () => StartRequested?.Invoke(), accent: true);
        _start.IsVisible = false;
        _zero = Ui.Button("Zero", ToggleZero);
        _zero.IsEnabled = false;
        ToolTip.SetTip(_zero, "Display-only zero: shows weight relative to now. The scale itself is not tared.");
        ToolTip.SetShowOnDisabled(_zero, true);

        var nav = new StackPanel { Width = 196, Margin = new Thickness(6, 10, 0, 6), Spacing = 2 };
        var content = new Panel { Margin = new Thickness(18, 16, 20, 16) };
        foreach (var (icon, title, page) in new (string, string, Control)[]
                 {
                     (Ui.Home, "Overview", Overview()), (Ui.Printer, "Printers", Printers()), (Ui.Scale, "Scales", Scales()),
                     (Ui.Lines, "Logs", Page("Logs", _logs)), (Ui.Info, "About", About()),
                 })
        {
            var index = _pages.Count;
            var label = Ui.Label(title);
            var item = new Border { Child = Ui.Row(Ui.Icon(icon), label), Padding = new Thickness(14, 9), CornerRadius = new CornerRadius(5), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand), Focusable = true };
            Avalonia.Automation.AutomationProperties.SetName(item, title);
            item.PointerPressed += (_, _) => Select(index);
            item.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) Select(index); };
            nav.Children.Add(item);
            content.Children.Add(page);
            _pages.Add((item, page));
        }

        var header = Header();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(nav, Dock.Left);
        Content = new DockPanel { Children = { header, nav, content } };

        _port.SelectionChanged += (_, _) => { if (_port.SelectedItem is PortItem p) StartLive(p.Port); };
        _live.Reading += w => Dispatcher.UIThread.Post(() => ShowWeight(w));
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) UpdateActivity(); };
        Closing += (_, e) =>
        {
            if (AllowClose || e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown) return;
            e.Cancel = true;
            Hide();
        };
        _overall.Set(PillKind.Neutral, "Checking");
        ShowNoWeight("No data");
        Select(0);
    }

    public event Action? RefreshRequested;
    public event Action? CheckForUpdatesRequested;
    public event Action? StartRequested;
    public event Action? WeightChanged;

    /// <summary>Lets the next close really close (Exit from the menu).</summary>
    public bool AllowClose { get; set; }

    internal Control LogsForScreenshot => _pages[3].Page;

    /// <summary>The weight now on screen, for the menu bar tooltip.</summary>
    public string? WeightText { get; private set; }

    public void Restore()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void Select(int index)
    {
        _page = index;
        for (var i = 0; i < _pages.Count; i++)
        {
            _pages[i].Page.IsVisible = i == index;
            _pages[i].Nav.Background = i == index ? Ui.NavSelected : Brushes.Transparent;
        }
        UpdateActivity();
        if (index == 1 && _last?.Printers is null) RefreshRequested?.Invoke();
    }

    // ------------------------------------------------------------------ layout

    private Border Header()
    {
        using var icon = typeof(MainWindow).Assembly.GetManifestResourceStream("icon.png")!;
        var logo = new Image { Source = new Bitmap(icon), Width = 44, Height = 44, Margin = new Thickness(0, 0, 12, 0) };
        RenderOptions.SetBitmapInterpolationMode(logo, BitmapInterpolationMode.HighQuality);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Label(AppInfo.ProductName, 19, true), Ui.Label("Version " + AppInfo.Version, 12, false, Ui.Muted) } };
        _updated.HorizontalAlignment = HorizontalAlignment.Right;
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4, Children = { _overall, _updated } };
        DockPanel.SetDock(logo, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        return new Border { Background = Ui.Card, BorderBrush = Ui.Border, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(20, 12), Height = 76, Child = new DockPanel { Children = { logo, right, titles } } };
    }

    private static DockPanel Page(string title, Control body, Control? right = null)
    {
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        if (right is not null)
        {
            DockPanel.SetDock(right, Dock.Right);
            top.Children.Add(right);
        }
        top.Children.Add(Ui.Label(title, 19, true));
        DockPanel.SetDock(top, Dock.Top);
        return new DockPanel { Children = { top, body } };
    }

    private DockPanel Overview()
    {
        var tiles = new UniformGrid { Columns = 3, ColumnSpacing = 12 };
        foreach (var (tile, page) in new[] { (_serviceTile, 0), (_printersTile, 1), (_scaleTile, 2) })
        {
            if (page > 0)
            {
                tile.Cursor = new Cursor(StandardCursorType.Hand);
                tile.PointerPressed += (_, _) => Select(page);
            }
            tiles.Children.Add(tile);
        }
        return Page("Overview", new StackPanel { Spacing = 14, Children = { tiles, _start, _problem } });
    }

    private DockPanel Printers() => Page("Printers",
        new ScrollViewer { Content = new StackPanel { Spacing = 10, Children = { _printers, _printerProblem } } }, Ui.Button("Refresh", () => RefreshRequested?.Invoke()));

    private DockPanel Scales()
    {
        var help = Ui.Label("In FreightDesk Online, open Scale Settings and choose this scale. If it is not listed there, enter its COM number.", 13, false, Ui.Muted);
        return Page("Scales", new ScrollViewer { Content = new StackPanel { Spacing = 12, Children = { Ui.Row(_port, _zero), Ui.CardOf(_dial, 12), help, _scaleNote } } });
    }

    private DockPanel About()
    {
        var facts = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*"), RowDefinitions = new RowDefinitions("28,28,28") };
        var site = Ui.Label("freightdesk.online", 13, false, Ui.Accent);
        site.Cursor = new Cursor(StandardCursorType.Hand);
        site.PointerPressed += (_, _) => Shell.Open("https://freightdesk.online");
        var row = 0;
        foreach (var (name, value) in new (string, Control)[] { ("Version", Ui.Label(AppInfo.Version)), ("Publisher", Ui.Label("Eniture Technology")), ("Website", site) })
        {
            var label = Ui.Label(name, 13, false, Ui.Muted);
            Grid.SetRow(label, row);
            Grid.SetRow(value, row++);
            Grid.SetColumn(value, 1);
            facts.Children.AddRange([label, value]);
        }
        var buttons = Ui.Row(Ui.Button("Check for updates", () => CheckForUpdatesRequested?.Invoke(), accent: true), Ui.Button("Open log folder", () => Shell.Open(LogReader.ServiceFolder)));
        var card = Ui.CardOf(new StackPanel { Spacing = 12, Children = { Ui.Label(AppInfo.ProductName, 16, true), facts, buttons } });
        return Page("About", new StackPanel
        {
            Spacing = 10, Children = { card, Ui.Label("Closing this window keeps the icon in the menu bar. Printing and scales keep working even after you choose Exit there.", 13, false, Ui.Muted) },
        });
    }

    // ------------------------------------------------------------------ data

    public void Apply(StatusSnapshot s, string? defaultPrinter)
    {
        _last = s;
        var h = s.Health;
        var running = s.Service == ServiceState.Running;
        var healthy = running && s.PortListening && h is not null;
        _overall.Set(healthy ? PillKind.Good : running ? PillKind.Warn : PillKind.Bad, healthy ? "Running" : running ? "Needs attention" : StatusText.Service(s.Service));
        _updated.Text = "Updated " + s.At.ToString("T", CultureInfo.CurrentCulture);
        _serviceTile.Set(healthy ? PillKind.Good : running ? PillKind.Warn : PillKind.Bad, StatusText.Service(s.Service).TrimEnd('…'));
        ToolTip.SetTip(_serviceTile, h is null ? StatusText.Listening(s) : string.Create(CultureInfo.CurrentCulture,
            $"{StatusText.Listening(s)}\nRunning for {AppInfo.FormatUptime(h.UptimeSeconds)}\nPrints today: {h.PrintsToday} (queued {h.QueueDepth})"));
        _start.IsVisible = s.Service == ServiceState.Stopped;
        Note(_problem, s.HealthProblem ?? (running && !s.PortListening ? $"Port {AppInfo.Port} is not open yet. See Logs." : null));
        if (s.Printers is not null)
        {
            _defaultPrinter = defaultPrinter;
            ApplyPrinters(s);
        }
        ApplyScales(s);
    }

    private static void Note(TextBlock t, string? text) => (t.Text, t.IsVisible) = (text, text is not null);

    private void ApplyPrinters(StatusSnapshot s)
    {
        bool IsDefault(string n) => string.Equals(n, _defaultPrinter, StringComparison.OrdinalIgnoreCase);
        var rows = s.Printers!.OrderByDescending(p => IsDefault(p.Name)).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var ready = rows.Count(p => p.VisibleToService == true);
        _printersTile.Set(ready > 0 ? PillKind.Good : rows.Count > 0 ? PillKind.Warn : PillKind.Bad, ready > 0 ? $"{ready} ready" : rows.Count > 0 ? "Unknown" : "None");
        _printers.Children.Clear();
        foreach (var p in rows)
        {
            var name = Ui.Row(Ui.Icon(Ui.Printer, Ui.Accent), Ui.Label(p.Name, 13, true));
            name.Spacing = 14;
            if (IsDefault(p.Name)) name.Children.Add(new Border { Background = Ui.AccentSoft, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2), Child = Ui.Label("Default", 12, false, Ui.Accent) });
            var test = Ui.Button("Test print", () => _ = TestPrintAsync(p.Name));
            DockPanel.SetDock(test, Dock.Right);
            _printers.Children.Add(Ui.CardOf(new DockPanel { Children = { test, name } }, 12));
        }
        Note(_printerProblem, rows.Count == 0 ? "No printers. Add one in System Settings, Printers & Scanners." : s.PrinterProblem);
    }

    private async Task TestPrintAsync(string printer)
    {
        try
        {
            await Task.Run(() => TestPage.Print(printer));
            TrayLog.Info($"Test page sent to {printer}");
            await Dialog.ShowAsync(this, "Test page sent", $"It was sent to {printer}.");
        }
        catch (IOException ex)
        {
            TrayLog.Error($"Test page on {printer} failed", ex);
            await Dialog.ShowAsync(this, "Could not print the test page", ex.Message);
        }
    }

    private void ApplyScales(StatusSnapshot s)
    {
        var names = StatusProbe.ConnectedPorts().ToDictionary(r => r.Com, r => $"{r.Name ?? "USB serial device"} ({r.Com})");
        var detected = (s.Health?.Scales ?? []).DistinctBy(x => x.Port).ToDictionary(x => x.Port, StringComparer.OrdinalIgnoreCase);
        var items = s.ComPorts.Union(detected.Keys, StringComparer.OrdinalIgnoreCase).OrderByDescending(detected.ContainsKey).ThenBy(p => p.Length).ThenBy(p => p, StringComparer.Ordinal)
            .Select(p => new PortItem(p, names.TryGetValue(p, out var n) ? n : detected.TryGetValue(p, out var d) ? d.Description ?? p : p)).ToList();
        if (_port.ItemsSource is not List<PortItem> shown || !shown.SequenceEqual(items))
        {
            var current = _live.Port;
            _port.ItemsSource = items;
            _port.SelectedItem = items.Find(i => i.Port == current) ?? items.FirstOrDefault();
        }
        _port.IsEnabled = items.Count > 0;
        if (items.Count == 0)
        {
            _live.Stop();
            _lastWeight = null;
            ClearZero();
            ShowNoWeight("No scale connected");
        }
        Note(_scaleNote, s.Health is null ? "The background service is not reachable." : null);
        UpdateActivity();
    }

    // ------------------------------------------------------------------ live weight

    private void StartLive(string port)
    {
        if (port != _live.Port)
        {
            _lastWeight = null;
            ClearZero();
            ShowNoWeight("Connecting");
        }
        if (Live) _live.Start(port);
        UpdateActivity();
    }

    /// <summary>
    /// Reads the scale only while a weight is on screen, or while a known scale can show its weight in the menu bar
    /// tooltip. Otherwise the port is left free for other programs.
    /// </summary>
    private void UpdateActivity()
    {
        _logs.SetActive(Live && IsVisible && _page == 3);
        var wanted = IsVisible ? _page is 0 or 2 : _last?.Health?.Scales is { Count: > 0 };
        if (wanted && Live && _port.SelectedItem is PortItem p) _live.Start(p.Port);
        else if (!wanted)
        {
            _live.Stop();
            SetWeightText(null);
        }
    }

    internal void ShowWeight(LiveWeight w)
    {
        if (!string.Equals(w.Port, (_port.SelectedItem as PortItem)?.Port, StringComparison.OrdinalIgnoreCase)) return;
        _lastWeight = w;
        if (w.Weight is { } raw && w.Error is null && decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var weight))
        {
            var point = raw.IndexOf('.', StringComparison.Ordinal);
            var value = weight - _zeroOffset;
            var text = value.ToString("F" + (point < 0 ? 0 : raw.Length - point - 1).ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture);
            var kind = w.Stable ? PillKind.Good : PillKind.Warn;
            _dial.Set(value, text, w.Unit ?? "", kind, (w.Stable ? "Stable" : "In motion") + (_zeroOffset != 0 ? " · zeroed" : ""));
            _scaleTile.Set(kind, $"{text} {w.Unit}");
            SetWeightText($"{text} {w.Unit}");
            _zero.IsEnabled = true;
            return;
        }
        ShowNoWeight(w.Error switch
        {
            "SCALE_CONNECTING" => "Connecting",
            "SERVICE_UNREACHABLE" => "Service not reachable",
            "SCALE_NOT_FOUND" => "Scale not found",
            "SCALE_BUSY" => "In use by another program",
            "SCALE_DISCONNECTED" => "Disconnected",
            "PARSER_MISMATCH" => "Unknown data from this device",
            "SETTINGS_CONFLICT" => "In use with other settings",
            null => w.Status switch { "over_weight" => "Over capacity", "fault" => "Scale fault", _ => "No data" },
            _ => "No data",
        }, w.Error == "SERVICE_UNREACHABLE" ? PillKind.Bad : PillKind.Neutral);
    }

    private void ShowNoWeight(string status, PillKind kind = PillKind.Neutral)
    {
        _dial.Set(null, "--", "", kind, status);
        _scaleTile.Set(kind, status == "Connecting" ? "…" : status == "No scale connected" ? "None" : "No data");
        _zero.IsEnabled = _zeroOffset != 0;
        SetWeightText(null);
    }

    private void SetWeightText(string? text)
    {
        if (text == WeightText) return;
        WeightText = text;
        WeightChanged?.Invoke();
    }

    private void ToggleZero()
    {
        if (_zeroOffset != 0) ClearZero();
        else if (decimal.TryParse(_lastWeight?.Weight, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v != 0) (_zeroOffset, _zero.Content) = (v, "Clear zero");
        if (_lastWeight is not null) ShowWeight(_lastWeight);
    }

    private void ClearZero() => (_zeroOffset, _zero.Content) = (0, "Zero");
}
