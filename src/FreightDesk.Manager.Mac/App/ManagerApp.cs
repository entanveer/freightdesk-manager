using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>Menu bar icon and window. It only watches the background part, which keeps printing after Exit.</summary>
internal sealed class ManagerApp : Application
{
    private static readonly TimeSpan UpdateEvery = TimeSpan.FromHours(6);

    private readonly StatusProbe _probe = new();
    private readonly UpdateChecker _updates = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly NativeMenuItem _statusItem = new("Status: Checking…") { IsEnabled = false };
    private readonly NativeMenuItem _updateItem = new("Check for updates…");
    private MainWindow _window = null!;
    private TrayIcon _icon = null!;
    private StatusSnapshot? _last;
    private DateTimeOffset _printersAt = DateTimeOffset.MinValue;
    private DateTimeOffset _updatesAt = DateTimeOffset.MinValue;
    private int _ticks;
    private bool _probing, _checking;

    internal static bool StartHidden { get; set; }

    public override void Initialize()
    {
        Name = AppInfo.ProductName;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return; // --screenshot
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _window = new MainWindow();
        _window.RefreshRequested += () => _ = RefreshAsync(true);
        _window.CheckForUpdatesRequested += () => _ = CheckForUpdatesAsync(true);
        _window.StartRequested += () => _ = StartServiceAsync();
        _window.WeightChanged += ShowTooltip;

        var open = new NativeMenuItem("Open FreightDesk Manager");
        open.Click += (_, _) => ShowWindow();
        _updateItem.Click += (_, _) => _ = CheckForUpdatesAsync(true);
        var exit = new NativeMenuItem("Exit");
        exit.Click += (_, _) => Exit(desktop);
        using var image = typeof(ManagerApp).Assembly.GetManifestResourceStream("menubar.png")!;
        _icon = new TrayIcon
        {
            Icon = new WindowIcon(new Bitmap(image)), ToolTipText = StatusText.Tooltip(null),
            Menu = [open, _statusItem, new NativeMenuItemSeparator(), _updateItem, new NativeMenuItemSeparator(), exit],
        };
        MacOSProperties.SetIsTemplateIcon(_icon, true); // follows the light or dark menu bar
        TrayIcon.SetIcons(this, [_icon]);

        // Opening the app again from Finder brings the window back.
        if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
            activatable.Activated += (_, e) => { if (e.Kind == ActivationKind.Reopen) ShowWindow(); };

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => Tick();
        timer.Start();
        if (!StartHidden) ShowWindow();
        _ = RefreshAsync(true);
        base.OnFrameworkInitializationCompleted();
    }

    private void ShowWindow()
    {
        _window.Restore();
        _ = RefreshAsync(false);
    }

    private void Tick()
    {
        if (SingleInstance.ShowRequested()) ShowWindow();
        // Hidden: every 15 seconds is enough for the tooltip.
        if (_window.IsVisible || ++_ticks % 3 == 0) _ = RefreshAsync(_window.IsVisible && DateTimeOffset.Now - _printersAt > TimeSpan.FromSeconds(30));
        if (DateTimeOffset.Now - _updatesAt > UpdateEvery) _ = CheckForUpdatesAsync(false);
    }

    private async Task RefreshAsync(bool includePrinters)
    {
        if (_probing) return;
        _probing = true;
        try
        {
            var (snapshot, printer) = await Task.Run(async () => (await _probe.ProbeAsync(includePrinters, _stop.Token), includePrinters ? TestPage.DefaultPrinter() : null));
            if (includePrinters) _printersAt = snapshot.At;
            if (_last is not null && _last.Service != snapshot.Service) TrayLog.Info($"Service {StatusText.Service(_last.Service)} -> {StatusText.Service(snapshot.Service)}");
            _last = snapshot;
            _statusItem.Header = "Status: " + StatusText.Summary(snapshot);
            _window.Apply(snapshot, printer);
            ShowTooltip();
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

    private void ShowTooltip() => _icon.ToolTipText = StatusText.Tooltip(_last, _window.WeightText);

    private async Task StartServiceAsync()
    {
        TrayLog.Info("Starting the background service");
        await Task.Run(LaunchAgent.Start);
        await Task.Delay(1500);
        await RefreshAsync(true);
    }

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
                _updateItem.Header = $"Update to {r.Latest}…";
                if (interactive) await InstallAsync(r);
            }
            else if (interactive)
            {
                await (r.Outcome == UpdateOutcome.Failed
                    ? Dialog.ShowAsync(_window, "Could not check for updates", r.Error ?? "")
                    : Dialog.ShowAsync(_window, "You are up to date", $"You have the latest version of FreightDesk Manager ({r.Current})."));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            TrayLog.Error("Update failed", ex);
            await Dialog.ShowAsync(_window, "Could not update FreightDesk Manager", ex.Message);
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
        if (!await Dialog.ShowAsync(_window, $"Update {r.Latest} available", $"You have {r.Current}. Your Mac asks for a password, and printing pauses briefly.{notes}", "Update", "Later")) return;
        if (!r.CanInstall)
        {
            Shell.Open((r.DownloadUrl ?? UpdateChecker.DefaultDownloadUrl).AbsoluteUri);
            return;
        }
        _updateItem.Header = "Downloading update…";
        try
        {
            UpdateChecker.LaunchInstaller(await Task.Run(() => _updates.DownloadAsync(r, null, _stop.Token)));
        }
        finally
        {
            _updateItem.Header = $"Update to {r.Latest}…";
        }
    }

    private void Exit(IClassicDesktopStyleApplicationLifetime desktop)
    {
        TrayLog.Info("Exit chosen; the background service keeps running");
        _stop.Cancel();
        _window.AllowClose = true;
        desktop.Shutdown();
    }
}
