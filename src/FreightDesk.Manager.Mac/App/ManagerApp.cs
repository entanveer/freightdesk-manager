using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Devolutions.AvaloniaTheme.MacOS;
using FreightDesk.Manager.Mac.Native;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>Menu bar icon, menus and window. It only watches the background part, which keeps printing after Quit.</summary>
internal sealed class ManagerApp : Application
{
    private static readonly TimeSpan UpdateEvery = TimeSpan.FromHours(6);

    private readonly StatusProbe _probe = new();
    private readonly UpdateChecker _updates = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<PillKind, WindowIcon> _icons = [];
    private readonly NativeMenuItem _statusItem = new("Checking…") { IsEnabled = false };
    private readonly NativeMenuItem _weightItem = new("Scale") { IsEnabled = false, IsVisible = false };
    private readonly NativeMenuItem _startItem = new("Start Background Service") { IsVisible = false };
    private readonly NativeMenuItem _updateItem = new("Check for Updates…");
    private MainWindow _window = null!;
    private TrayIcon _icon = null!;
    private PillKind _shownHealth = PillKind.Neutral;
    private StatusSnapshot? _last;
    private UpdateCheckResult? _available;
    private DateTimeOffset _printersAt = DateTimeOffset.MinValue;
    private DateTimeOffset _updatesAt = DateTimeOffset.MinValue;
    private int _ticks, _stoppedLooks;
    private bool _wasRunning, _probing, _printersWanted, _checking;

    internal static bool StartHidden { get; set; }

    public override void Initialize()
    {
        Name = AppInfo.ProductName;
        var theme = new DevolutionsMacOsTheme();
        theme.EndInit(); // loads the styles; only XAML calls it by itself
        Styles.Add(theme);
        Resources.MergedDictionaries.Add(Ui.Colors());
        ShowAccent(PlatformSettings?.GetColorValues());
        if (PlatformSettings is not null) PlatformSettings.ColorValuesChanged += (_, colors) => ShowAccent(colors);
        // Must be set here: right after this, the toolkit would put its own About item there.
        NativeMenu.SetMenu(this, [Item("About FreightDesk Manager", () => Show(4)), new NativeMenuItemSeparator(), Item("Check for Updates…", () => _ = CheckForUpdatesAsync(true))]);
    }

    /// <summary>The accent colour chosen in System Settings, Appearance.</summary>
    private void ShowAccent(PlatformColorValues? colors)
    {
        Resources[Ui.Accent] = new SolidColorBrush(colors?.AccentColor1 is { A: > 0 } c ? c : Color.Parse("#0A7AFF"));
        _window?.AccentChanged();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return; // --screenshot
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        desktop.ShutdownRequested += (_, _) =>
        {
            TrayLog.Info("Window quits; the background service keeps running");
            _stop.Cancel();
            _window.AllowClose = true;
        };
        Ui.Animate = !Desktop.ReduceMotion;
        Desktop.PrepareAlerts();
        _window = new MainWindow();
        _window.RefreshRequested += () => _ = RefreshAsync(true);
        _window.CheckForUpdatesRequested += () => _ = CheckForUpdatesAsync(true);
        _window.StartRequested += () => _ = StartServiceAsync();
        _window.UninstallRequested += () => _ = UninstallAsync();
        _window.WeightChanged += ShowWeight;
        _window.Activated += (_, _) => _ = RefreshAsync(false);

        foreach (var i in NativeMenu.GetMenu(this)!.Items.OfType<NativeMenuItem>()) // the toolkit has added Services, Hide and Quit
        {
            if (i.Header == "Quit") i.Header = "Quit FreightDesk Manager";
            else if (i.Header == "Hide Others") i.Gesture = new KeyGesture(Key.H, KeyModifiers.Meta | KeyModifiers.Alt);
        }
        NativeMenu.SetMenu(_window, WindowMenus());

        _startItem.Click += (_, _) => _ = StartServiceAsync();
        _updateItem.Click += (_, _) => _ = CheckForUpdatesAsync(true);
        var menu = new NativeMenu
        {
            _statusItem, _weightItem, _startItem, new NativeMenuItemSeparator(), Item("Open FreightDesk Manager", ShowWindow), _updateItem, new NativeMenuItemSeparator(),
            Item("Quit FreightDesk Manager", () => desktop.TryShutdown()),
        };
        menu.Opening += (_, _) => _ = RefreshAsync(false);
        _icon = new TrayIcon { Icon = Icon(PillKind.Neutral), ToolTipText = StatusText.Tooltip(null), Menu = menu };
        TrayIcon.SetIcons(this, [_icon]);

        // Opening the app again from Finder brings the window back.
        if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
            activatable.Activated += (_, e) => { if (e.Kind == ActivationKind.Reopen) ShowWindow(); };
        SingleInstance.Listen(() => Dispatcher.UIThread.Post(ShowWindow));

        Notifications.Clicked += id => Dispatcher.UIThread.Post(() =>
        {
            ShowWindow();
            if (id == "update") _ = CheckForUpdatesAsync(true);
        });
        Notifications.Start();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => Tick();
        timer.Start();
        if (!StartHidden) ShowWindow();
        _ = RefreshAsync(true);
        base.OnFrameworkInitializationCompleted();
        TrayLog.Info($"Window ready after {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:F0} ms");
    }

    // ------------------------------------------------------------------ menus

    private static NativeMenuItem Item(string text, Action click, Key key = Key.None, KeyModifiers modifiers = KeyModifiers.Meta)
    {
        var i = new NativeMenuItem(text);
        if (key != Key.None) i.Gesture = new KeyGesture(key, modifiers);
        i.Click += (_, _) => click();
        return i;
    }

    private NativeMenu WindowMenus()
    {
        TextBox? Box() => _window.FocusManager?.GetFocusedElement() as TextBox;
        return
        [
            new NativeMenuItem("File") { Menu = [Item("Export Logs…", () => _window.Logs.Export(), Key.E), new NativeMenuItemSeparator(), Item("Close Window", () => _window.Close(), Key.W)] },
            new NativeMenuItem("Edit")
            {
                Menu =
                [
                    Item("Cut", () => Box()?.Cut(), Key.X), Item("Copy", () => { if (Box() is { } b) b.Copy(); else if (_window.Logs.IsVisible) _window.Logs.Copy(); }, Key.C), Item("Paste", () => Box()?.Paste(), Key.V),
                    Item("Select All", () => { if (Box() is { } b) b.SelectAll(); else if (_window.Logs.IsVisible) _window.Logs.SelectAll(); }, Key.A), new NativeMenuItemSeparator(), Item("Find in Logs…", () => _window.FindInLogs(), Key.F),
                ],
            },
            new NativeMenuItem("View")
            {
                Menu =
                [
                    Item("Overview", () => _window.Select(0), Key.D1), Item("Printers", () => _window.Select(1), Key.D2), Item("Scales", () => _window.Select(2), Key.D3), Item("Logs", () => _window.Select(3), Key.D4),
                    new NativeMenuItemSeparator(), Item("Refresh", () => _ = RefreshAsync(true), Key.R),
                ],
            },
            new NativeMenuItem("Window")
            {
                Menu = [Item("Minimize", () => _window.WindowState = WindowState.Minimized, Key.M), Item("Zoom", () => _window.WindowState = _window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized)],
            },
            new NativeMenuItem("Help") { Menu = [Item("FreightDesk Online Website", () => Shell.Open("https://freightdesk.online"))] },
        ];
    }

    private WindowIcon Icon(PillKind kind)
    {
        if (_icons.TryGetValue(kind, out var icon)) return icon;
        using var picture = Ui.Picture($"menubar-{kind.ToString().ToLowerInvariant()}.png");
        return _icons[kind] = new WindowIcon(picture);
    }

    private void ShowWindow()
    {
        _window.Restore();
        _ = RefreshAsync(DateTimeOffset.Now - _printersAt > TimeSpan.FromSeconds(30));
    }

    private void Show(int page)
    {
        ShowWindow();
        _window.Select(page);
    }

    // ------------------------------------------------------------------ status

    private void Tick()
    {
        if (SingleInstance.ShowRequested()) ShowWindow();
        // Hidden: every 15 seconds is enough for the icon.
        if (_window.IsVisible || ++_ticks % 3 == 0) _ = RefreshAsync(_window.IsVisible && DateTimeOffset.Now - _printersAt > TimeSpan.FromSeconds(30));
        if (DateTimeOffset.Now - _updatesAt > UpdateEvery) _ = CheckForUpdatesAsync(false);
    }

    private async Task RefreshAsync(bool includePrinters)
    {
        _printersWanted |= includePrinters;
        if (_probing) return; // the running refresh continues with the printers
        _probing = true;
        try
        {
            do
            {
                var printers = _printersWanted;
                _printersWanted = false;
                var (snapshot, printer) = await Task.Run(async () => (await _probe.ProbeAsync(printers, _stop.Token), printers ? TestPage.DefaultPrinter() : null));
                if (printers) _printersAt = snapshot.At;
                Apply(snapshot, printer);
            }
            while (_printersWanted);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            TrayLog.Error("Status refresh failed", ex);
        }
        finally
        {
            _probing = false;
        }
    }

    private void Apply(StatusSnapshot s, string? defaultPrinter)
    {
        if (s.Health is { } h && _window.Scales.Reading) s = s with { Health = h with { Connections = Math.Max(0, h.Connections - 1) } }; // not counting this app
        var previous = _last;
        _last = s;
        if (previous is not null && previous.Service != s.Service) TrayLog.Info($"Service {StatusText.Service(previous.Service)} -> {StatusText.Service(s.Service)}");
        if (s.Service == ServiceState.Running) (_wasRunning, _stoppedLooks) = (true, 0);
        else if (s.Service is ServiceState.Stopped or ServiceState.NotInstalled) _stoppedLooks++;
        if (_wasRunning && _stoppedLooks == 2) // after a crash, launchd has it back before the second look
        {
            _wasRunning = false;
            Notifications.Show("service", "FreightDesk Manager stopped", "Printing and scales for FreightDesk Online are unavailable until the background service runs again.");
        }

        var kind = StatusText.Health(s);
        if (kind != _shownHealth) _icon.Icon = Icon(_shownHealth = kind);
        _statusItem.Header = StatusText.Summary(s);
        _startItem.IsVisible = s.Service == ServiceState.Stopped;
        _window.Apply(s, defaultPrinter);
        ShowWeight();
    }

    private void ShowWeight()
    {
        var weight = _window.WeightText;
        (_weightItem.Header, _weightItem.IsVisible) = ("Scale: " + weight, weight is not null);
        _icon.ToolTipText = StatusText.Tooltip(_last, weight);
    }

    private async Task StartServiceAsync()
    {
        TrayLog.Info("Starting the background service");
        await Task.Run(LaunchAgent.Start);
        for (var i = 0; i < 10 && _last?.Health is null; i++)
        {
            await Task.Delay(500);
            await RefreshAsync(false);
        }
        await RefreshAsync(true);
    }

    // ------------------------------------------------------------------ update and uninstall

    private async Task CheckForUpdatesAsync(bool interactive)
    {
        if (_checking) return;
        _checking = true;
        _updatesAt = DateTimeOffset.Now;
        try
        {
            var r = await Task.Run(() => _updates.CheckAsync(AppInfo.Version, _stop.Token));
            TrayLog.Info($"Update check: {r.Outcome}, installed {r.Current}, latest {r.Latest ?? "?"}{(r.Error is null ? "" : ", " + r.Error)}");
            if (r.Outcome == UpdateOutcome.UpdateAvailable)
            {
                var isNew = _available?.Latest != r.Latest;
                _available = r;
                _updateItem.Header = $"Update to {r.Latest}…";
                _window.ShowUpdate(r.Latest);
                if (interactive) await InstallAsync(r);
                else if (isNew) Notifications.Show("update", $"Update {r.Latest} available", $"FreightDesk Manager {r.Latest} is ready (you have {r.Current}). Click to update.");
            }
            else if (interactive)
            {
                var owner = _window.IsVisible ? _window : null;
                if (r.Outcome == UpdateOutcome.Failed) await Dialog.ShowAsync(owner, "Could not check for updates", r.Error ?? "", warning: true);
                else await Dialog.ShowAsync(owner, "You’re up to date", $"FreightDesk Manager {r.Current} is the latest version.");
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            TrayLog.Error("Update failed", ex);
            await Dialog.ShowAsync(_window, "Could not update FreightDesk Manager", ex.Message, warning: true);
        }
        finally
        {
            _checking = false;
        }
    }

    /// <summary>Downloads the package, checks its size and SHA-256 against FreightDesk Online, then opens it.</summary>
    private async Task InstallAsync(UpdateCheckResult r)
    {
        var notes = string.IsNullOrWhiteSpace(r.Notes) ? "" : "\n\n" + r.Notes;
        if (!await Dialog.ShowAsync(_window, $"FreightDesk Manager {r.Latest} is available", $"You have {r.Current}. Your Mac asks for a password, printing pauses briefly, and the window opens again when it is done.{notes}", "Update", "Later")) return;
        if (!r.CanInstall)
        {
            Shell.Open((r.DownloadUrl ?? UpdateChecker.DefaultDownloadUrl).AbsoluteUri);
            return;
        }
        Show(4);
        try
        {
            void ShowProgress(int percent)
            {
                _updateItem.Header = $"Downloading Update… {percent}%";
                _window.ShowUpdate(r.Latest, $"Downloading {r.Latest}… {percent}%", percent, busy: true);
            }
            ShowProgress(0);
            var package = await Task.Run(() => _updates.DownloadAsync(r, new Progress<int>(p => Dispatcher.UIThread.Post(() => { if (_updateItem.Header!.Contains('%', StringComparison.Ordinal)) ShowProgress(p); })), _stop.Token));
            UpdateChecker.LaunchInstaller(package);
        }
        finally
        {
            _updateItem.Header = $"Update to {r.Latest}…";
            _window.ShowUpdate(r.Latest);
        }
    }

    private async Task UninstallAsync()
    {
        if (!await Dialog.ShowAsync(_window, "Uninstall FreightDesk Manager?", "FreightDesk Online can no longer print or read scales on this Mac. Your Mac asks for a password. Your settings and logs are kept.", "Uninstall", "Cancel", warning: true)) return;
        TrayLog.Info("Uninstall chosen");
        try
        {
            var script = Path.Combine(AppContext.BaseDirectory, "..", "Resources", "uninstall.sh");
            await Task.Run(() => new SystemCommand(TimeSpan.FromMinutes(10)).Run("/usr/bin/osascript", // time to type the password
                ["-e", "on run argv", "-e", "do shell script \"/bin/bash \" & quoted form of item 1 of argv with prompt \"FreightDesk Manager wants to uninstall itself.\" with administrator privileges", "-e", "end run", Path.GetFullPath(script)]));
        }
        catch (IOException ex)
        {
            TrayLog.Warn("Uninstall did not finish: " + ex.Message);
            if (!ex.Message.Contains("-128", StringComparison.Ordinal)) await Dialog.ShowAsync(_window, "Could not uninstall FreightDesk Manager", ex.Message, warning: true); // -128: cancelled
        }
    }
}
