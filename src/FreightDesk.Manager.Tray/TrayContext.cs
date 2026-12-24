using System.ComponentModel;
using System.Diagnostics;

namespace FreightDesk.Manager.Tray;

/// <summary>
/// Owns the notification-area icon, its menu, the status window and the refresh/update timers.
/// "Exit" ends only this per-user process; the service and its WebSocket keep running.
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private static readonly TimeSpan PrinterRefresh = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FirstUpdateCheck = TimeSpan.FromSeconds(30); // "on start", once the desktop has settled
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(6);

    private readonly StatusForm _form = new();
    private readonly Icon _trayIcon = AppInfo.LoadIcon(SystemInformation.SmallIconSize.Width);
    private readonly Dictionary<PillKind, Icon> _healthIcons = [];
    private PillKind _shownHealth = PillKind.Neutral;
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly System.Windows.Forms.Timer _refreshTimer = new() { Interval = 5000 };
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = (int)FirstUpdateCheck.TotalMilliseconds };
    private readonly StatusProbe _probe = new();
    private readonly UpdateChecker _updates = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly TrayPrintServer _printServer = new();

    private StatusSnapshot? _last;
    private DateTimeOffset _printersAt = DateTimeOffset.MinValue;
    private bool _probing, _checkingUpdates, _installing, _exiting;
    private UpdateCheckResult? _pendingUpdate;
    private int _hiddenTicks;
    private string? _notifiedVersion;
    private Uri? _balloonUrl;

    public TrayContext(TrayOptions options, SingleInstance instance)
    {
        // A real window handle even while hidden, so the installer's CloseApplication (WM_CLOSE) reaches us.
        _ = _form.Handle;
        _form.RefreshRequested += (_, _) => _ = RefreshAsync(includePrinters: true);
        _form.CheckForUpdatesRequested += (_, _) => _ = CheckForUpdatesAsync(interactive: true);
        _form.StartServiceRequested += (_, _) => StartService();
        _form.WeightChanged += (_, _) => { if (_last is not null && _icon is not null) _icon.Text = StatusText.Tooltip(_last, _form.WeightText); };
        _form.VisibleChanged += (_, _) => { if (_form.Visible) _ = RefreshAsync(includePrinters: true); };
        _form.FormClosed += (_, _) =>
        {
            if (_exiting) return;
            TrayLog.Info("Window closed by Windows or the installer; exiting the tray");
            Shutdown(closeForm: false);
        };

        var menu = new ContextMenuStrip { ShowItemToolTips = true };
        var open = new ToolStripMenuItem("Open FreightDesk Manager", null, (_, _) => ShowWindow());
        open.Font = new Font(open.Font, FontStyle.Bold);
        _statusItem = new ToolStripMenuItem("Status: " + StatusText.Summary(null), null, (_, _) => ShowWindow());
        var updates = new ToolStripMenuItem("Check for updates…", null, (_, _) => _ = CheckForUpdatesAsync(interactive: true));
        var exit = new ToolStripMenuItem("Exit", null, (_, _) => Exit())
        {
            ToolTipText = "Closes this tray icon only. Printing and scales keep working in the background.",
        };
        menu.Items.AddRange([open, _statusItem, new ToolStripSeparator(), updates, new ToolStripSeparator(), exit]);

        _icon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = StatusText.Tooltip(null),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => ShowWindow();
        _icon.BalloonTipClicked += (_, _) =>
        {
            if (_pendingUpdate is not null) PromptUpdate(_pendingUpdate);
            else if (_balloonUrl is not null) OpenUrl(_balloonUrl);
            else ShowWindow();
        };

        _refreshTimer.Tick += (_, _) => _ = RefreshAsync(includePrinters: false);
        _refreshTimer.Start();
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = (int)UpdateInterval.TotalMilliseconds;
            _ = CheckForUpdatesAsync(interactive: false);
        };
        _updateTimer.Start();

        instance.Listen(() =>
        {
            try { _form.BeginInvoke(ShowWindow); }
            catch (InvalidOperationException) { } // window already gone (exiting)
        });

        _printServer.Start();

        if (options.Background) _ = RefreshAsync(includePrinters: false);
        else ShowWindow();
    }

    private void ShowWindow()
    {
        if (_exiting) return;
        _form.Restore();
    }

    private async Task RefreshAsync(bool includePrinters)
    {
        if (_probing || _exiting) return;
        var visible = _form.Visible;
        if (!visible && !includePrinters && ++_hiddenTicks % 3 != 0) return; // hidden: every 15 s is enough for the icon
        includePrinters |= visible && DateTimeOffset.Now - _printersAt > PrinterRefresh;

        _probing = true;
        try
        {
            var token = _cts.Token;
            var snapshot = await Task.Run(() => _probe.ProbeAsync(includePrinters, token), token);
            if (_exiting) return;
            if (includePrinters) _printersAt = snapshot.At;
            Apply(snapshot);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            TrayLog.Error("Status refresh failed", ex);
        }
        finally
        {
            _probing = false;
        }
    }

    private void Apply(StatusSnapshot s)
    {
        var previous = _last;
        _last = s;
        _icon.Text = StatusText.Tooltip(s, _form.WeightText);
        SetHealthIcon(StatusText.Health(s));
        _statusItem.Text = "Status: " + StatusText.Summary(s);
        _form.Apply(s);

        if (previous is not null && previous.Service != s.Service)
            TrayLog.Info($"Service {StatusText.Service(previous.Service)} -> {StatusText.Service(s.Service)}");
        if (previous is { Service: ServiceState.Running } && s.Service is ServiceState.Stopped or ServiceState.NotInstalled)
        {
            Balloon("FreightDesk Manager service stopped",
                "Silent printing and scales for FreightDesk Online are unavailable until the service runs again.", ToolTipIcon.Warning, null);
        }
    }

    /// <summary>The FreightDesk icon with a green / amber / red dot for the service health.</summary>
    private void SetHealthIcon(PillKind kind)
    {
        if (kind == _shownHealth) return;
        _shownHealth = kind;
        if (kind == PillKind.Neutral)
        {
            _icon.Icon = _trayIcon;
            return;
        }
        if (!_healthIcons.TryGetValue(kind, out var icon))
        {
            icon = TrayIcons.WithDot(_trayIcon, Glyphs.For(kind) == Theme.Good ? Color.FromArgb(16, 160, 16) : Glyphs.For(kind) == Theme.Warn ? Color.FromArgb(234, 160, 0) : Color.FromArgb(220, 38, 38));
            _healthIcons[kind] = icon;
        }
        _icon.Icon = icon;
    }

    private async Task CheckForUpdatesAsync(bool interactive)
    {
        if (_checkingUpdates || _exiting) return;
        _checkingUpdates = true;
        try
        {
            var token = _cts.Token;
            var r = await Task.Run(() => _updates.CheckAsync(AppInfo.Version, token), token);
            TrayLog.Info($"Update check ({(interactive ? "manual" : "scheduled")}, {_updates.BaseUrl}): {r.Outcome}, installed {r.Current}, latest {r.Latest ?? "?"}{(r.Error is null ? "" : ", " + r.Error)}");
            if (_exiting) return;

            var owner = _form.Visible ? _form : null;
            switch (r.Outcome)
            {
                case UpdateOutcome.UpdateAvailable when interactive:
                    _pendingUpdate = r;
                    PromptUpdate(r);
                    break;
                case UpdateOutcome.UpdateAvailable when _notifiedVersion != r.Latest:
                    _notifiedVersion = r.Latest;
                    _pendingUpdate = r;
                    Balloon($"Update {r.Latest} available", $"FreightDesk Manager {r.Latest} is ready (you have {r.Current}). Click to update.",
                        ToolTipIcon.Info, null);
                    break;
                case UpdateOutcome.UpToDate or UpdateOutcome.NoRelease when interactive:
                    MessageBox.Show(owner, $"You have the latest version of FreightDesk Manager ({r.Current}).",
                        AppInfo.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    break;
                case UpdateOutcome.Failed when interactive:
                    MessageBox.Show(owner, "Could not check for updates.\n\n" + r.Error,
                        AppInfo.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    break;
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            TrayLog.Error("Update check failed", ex);
        }
        finally
        {
            _checkingUpdates = false;
        }
    }

    /// <summary>"Update X available" with Update / Later buttons (a Windows task dialog).</summary>
    private void PromptUpdate(UpdateCheckResult r)
    {
        if (_installing || _exiting) return;
        var update = new TaskDialogButton("Update");
        var later = new TaskDialogButton("Later");
        var page = new TaskDialogPage
        {
            Caption = AppInfo.ProductName,
            Heading = $"Update {r.Latest} available",
            Text = $"You have {r.Current}. Updating takes about a minute; Windows asks for permission, printing pauses briefly and the window reopens when it is done."
                + (string.IsNullOrWhiteSpace(r.Notes) ? "" : "\n\n" + r.Notes),
            Icon = TaskDialogIcon.Information,
            Buttons = { update, later },
            DefaultButton = update,
            AllowCancel = true,
        };
        if (!r.CanInstall)
            page.Footnote = new TaskDialogFootnote("The update server did not send a checksum, so the download opens in your browser instead.");
        var owner = _form.Visible ? _form : null;
        var choice = owner is null ? TaskDialog.ShowDialog(page) : TaskDialog.ShowDialog(owner, page);
        if (choice != update) return;
        if (!r.CanInstall)
        {
            OpenUrl(r.DownloadUrl ?? UpdateChecker.DefaultDownloadUrl);
            return;
        }
        _ = InstallAsync(r);
    }

    /// <summary>Downloads to %TEMP%, verifies size + sha256, then runs msiexec /passive elevated. The MSI restarts the tray.</summary>
    private async Task InstallAsync(UpdateCheckResult r)
    {
        if (_installing) return;
        _installing = true;
        try
        {
            Balloon($"Downloading FreightDesk Manager {r.Latest}", "The installer starts when the download is verified.", ToolTipIcon.Info, null);
            var last = -1;
            var progress = new Progress<int>(p =>
            {
                if (p / 10 == last) return;
                last = p / 10;
                _icon.Text = StatusText.Tooltip(_last, null).Split('\n')[0] + $"\nDownloading update {p}%";
            });
            var token = _cts.Token;
            var path = await Task.Run(() => _updates.DownloadAsync(r, progress, token), token);
            TrayLog.Info($"Update {r.Latest} downloaded and verified (sha256 {r.Sha256}, {r.Size} bytes): {path}");
            _pendingUpdate = null;
            if (!UpdateChecker.LaunchInstaller(path))
            {
                Balloon("Update not installed", "Windows permission was declined. Choose Check for updates to try again.", ToolTipIcon.Warning, null);
                _pendingUpdate = r;
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException
                                   or InvalidOperationException or TaskCanceledException or System.ComponentModel.Win32Exception)
        {
            TrayLog.Error($"Update {r.Latest} failed", ex);
            MessageBox.Show(_form.Visible ? _form : null, $"Could not install FreightDesk Manager {r.Latest}.\n\n{ex.Message}",
                AppInfo.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _installing = false;
            if (_last is not null) _icon.Text = StatusText.Tooltip(_last, _form.WeightText);
        }
    }

    /// <summary>Starting the service needs admin rights, so it goes through UAC (plan §3.5, IPC row). Never stops it.</summary>
    private void StartService()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "sc.exe"),
                Arguments = "start " + AppInfo.ServiceName,
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            TrayLog.Info("Asked Windows to start the service");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: UAC declined
        {
            TrayLog.Info("Start service: UAC prompt declined");
        }
        catch (Win32Exception ex)
        {
            TrayLog.Error("Start service failed", ex);
        }
    }

    private void Balloon(string title, string text, ToolTipIcon icon, Uri? url)
    {
        _balloonUrl = url;
        _icon.ShowBalloonTip(10_000, title, text, icon);
    }

    private static void OpenUrl(Uri url)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            TrayLog.Error("Could not open " + url, ex);
        }
    }

    private void Exit()
    {
        if (_exiting) return;
        TrayLog.Info("Exit chosen from the tray menu; the service keeps running");
        Shutdown(closeForm: true);
    }

    private void Shutdown(bool closeForm)
    {
        _exiting = true;
        _cts.Cancel();
        _refreshTimer.Stop();
        _updateTimer.Stop();
        _icon.Visible = false;
        if (closeForm)
        {
            _form.AllowClose();
            _form.Close();
        }
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _icon.Dispose();
            _trayIcon.Dispose();
            foreach (var i in _healthIcons.Values) i.Dispose();
            _refreshTimer.Dispose();
            _updateTimer.Dispose();
            _probe.Dispose();
            _printServer.Dispose();
            _updates.Dispose();
            _cts.Dispose();
            _form.Dispose();
        }
        base.Dispose(disposing);
    }
}
