using System.Globalization;

namespace FreightDesk.Manager.Tray;

/// <summary>
/// The status window (2.0.4): header with logo, version and overall pill; left navigation; short pages with
/// big tiles, printer cards, a weight dial and the logs. Details live in tooltips. Closing it (X) only hides it;
/// the tray and the service keep running. It never controls the service except "Start service" when stopped (UAC).
/// </summary>
internal sealed class StatusForm : Form
{
    private readonly ToolTip _tips = new() { AutoPopDelay = 15000, InitialDelay = 400 };
    private readonly Pill _overall = new();
    private readonly Label _updated = MutedLabel();
    private readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = Theme.Window, Padding = new Padding(8, 4, 20, 16) };
    private readonly List<(NavItem Nav, Control Page)> _pages = [];

    // Overview
    private readonly Tile _serviceTile = new(Glyphs.Service, "Service");
    private readonly Tile _printersTile = new(Glyphs.Printer, "Printers");
    private readonly Tile _scaleTile = new(Glyphs.Scale, "Scale");
    private readonly Button _startService = AccentButton("Start service");
    private readonly Label _healthProblem = NoteLabel(Theme.Bad);

    // Printers
    private readonly Panel _printerList = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Window, Padding = new Padding(0, 0, 4, 0) };
    private readonly CheckBox _showUnsupported = new() { AutoSize = true, Text = "Show unsupported", Margin = new Padding(12, 7, 0, 0) };
    private readonly Label _printerProblem = NoteLabel(Theme.Muted);

    // Scales
    private readonly WeightDial _dial = new() { Anchor = AnchorStyles.None };
    private readonly ComboBox _port = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300, Margin = new Padding(0, 2, 10, 0) };
    private readonly Button _zero = SecondaryButton("Zero");
    private readonly Label _scaleNote = NoteLabel(Theme.Muted);
    private readonly ScaleLiveReader _live = new();
    private Dictionary<string, string> _portNames = new(StringComparer.OrdinalIgnoreCase);
    private decimal _zeroOffset;
    private string? _zeroPort;

    private StatusSnapshot? _last;
    private LiveWeight? _lastWeight;
    private bool _allowClose;
    private int _page;

    public event EventHandler? RefreshRequested;
    public event EventHandler? CheckForUpdatesRequested;
    public event EventHandler? StartServiceRequested;

    /// <summary>Raised when the live weight text changes (for the tray tooltip).</summary>
    public event EventHandler? WeightChanged;

    /// <summary>Latest live weight, e.g. "12.40 lb", or null when no scale is reading.</summary>
    public string? WeightText { get; private set; }

    public StatusForm()
    {
        Text = AppInfo.ProductName;
        Icon = AppInfo.LoadIcon(32);
        Font = Theme.Body;
        BackColor = Theme.Window;
        ForeColor = Theme.Text;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(940, 640);
        MinimumSize = new Size(720, 520);
        ShowInTaskbar = true;
        DoubleBuffered = true;

        var nav = new Panel { Dock = DockStyle.Left, Width = 196, BackColor = Theme.Window, Padding = new Padding(6, 6, 0, 6) };
        AddPage(nav, "\uE80F", "Overview", BuildOverview());
        AddPage(nav, "\uE749", "Printers", BuildPrinters());
        AddPage(nav, "\uE9D9", "Scales", BuildScales());
        AddPage(nav, "\uE9F9", "Logs", BuildLogs());
        AddPage(nav, "\uE946", "About", BuildAbout());

        Controls.Add(_content);
        Controls.Add(nav);
        Controls.Add(BuildHeader());
        Select(0);

        _port.SelectedIndexChanged += (_, _) => { if (_port.SelectedItem is PortItem p) StartLive(p.Port); };
        _zero.Click += (_, _) => ToggleZero();
        _showUnsupported.CheckedChanged += (_, _) => { if (_last?.Printers is not null) ApplyPrinters(_last); };
        _startService.Click += (_, _) => StartServiceRequested?.Invoke(this, EventArgs.Empty);
        _live.Reading += w => { try { BeginInvoke(() => ShowWeight(w)); } catch (InvalidOperationException) { } };
        VisibleChanged += (_, _) => UpdateLive();
        _overall.Set(PillKind.Neutral, "Checking");
        _tips.SetToolTip(_zero, "Display-only zero: shows weight relative to now. The scale itself is not tared.");
        ShowNoWeight("No data");
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyWindowChrome(Handle);
    }

    /// <summary>Lets the next Close() really close (Exit from the tray menu).</summary>
    public void AllowClose() => _allowClose = true;

    public void Restore()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // X and Alt+F4 hide. WM_CLOSE from outside (installer CloseApplication) or shutdown really closes.
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        _live.Stop();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _live.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }

    // ------------------------------------------------------------------ layout

    private Control BuildHeader()
    {
        var header = new TableLayoutPanel { Dock = DockStyle.Top, Height = 76, ColumnCount = 3, BackColor = Theme.Card, Padding = new Padding(20, 12, 20, 10) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        using (var icon = AppInfo.LoadIcon(48))
            header.Controls.Add(new PictureBox { Image = icon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(44, 44), Margin = new Padding(0, 4, 12, 0) }, 0, 0);
        var titles = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left, Margin = Padding.Empty };
        titles.Controls.Add(new Label { Text = AppInfo.ProductName, Font = Theme.Title, AutoSize = true, Margin = Padding.Empty });
        titles.Controls.Add(new Label { Text = "Version " + AppInfo.Version, Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = true, Margin = new Padding(2, 0, 0, 0) });
        header.Controls.Add(titles, 1, 0);
        var right = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        _overall.Anchor = AnchorStyles.Right;
        right.Controls.Add(_overall);
        _updated.Anchor = AnchorStyles.Right;
        right.Controls.Add(_updated);
        header.Controls.Add(right, 2, 0);
        header.Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1); };
        return header;
    }

    private void AddPage(Panel nav, string glyph, string title, Control page)
    {
        var item = new NavItem(glyph, title);
        var index = _pages.Count;
        item.Click += (_, _) => Select(index);
        nav.Controls.Add(item);
        item.BringToFront(); // DockStyle.Top stacks in reverse order
        page.Visible = false;
        page.Dock = DockStyle.Fill;
        _content.Controls.Add(page);
        _pages.Add((item, page));
    }

    /// <summary>Shows one page (0 Overview, 1 Printers, 2 Scales, 3 Logs, 4 About).</summary>
    public void ShowPage(int index) => Select(index);

    private void Select(int index)
    {
        _page = index;
        for (var i = 0; i < _pages.Count; i++)
        {
            _pages[i].Nav.Selected = i == index;
            _pages[i].Page.Visible = i == index;
        }
        UpdateLive();
        if (index == 1 && _last?.Printers is null) RefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    private static (Panel Page, TableLayoutPanel Grid) Page(string title, Control? right = null)
    {
        var page = new Panel { BackColor = Theme.Window, Padding = new Padding(12, 12, 4, 4), AutoScroll = true, AutoScrollMinSize = new Size(0, 380) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.Window };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(new Label { Text = title, Font = Theme.Title, AutoSize = true, Margin = new Padding(0, 0, 0, 14) }, 0, 0);
        if (right is not null)
        {
            right.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            grid.Controls.Add(right, 1, 0);
        }
        page.Controls.Add(grid);
        return (page, grid);
    }

    private static void AddRow(TableLayoutPanel t, Control c, SizeType size = SizeType.AutoSize, float height = 0)
    {
        t.RowStyles.Add(new RowStyle(size, height));
        t.Controls.Add(c, 0, t.RowStyles.Count - 1);
        t.SetColumnSpan(c, t.ColumnCount);
    }

    private Control BuildOverview()
    {
        var (page, grid) = Page("Overview");
        var tiles = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, Height = 144, BackColor = Theme.Window, Margin = Padding.Empty };
        for (var i = 0; i < 3; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        tiles.Controls.Add(_serviceTile, 0, 0);
        tiles.Controls.Add(_printersTile, 1, 0);
        tiles.Controls.Add(_scaleTile, 2, 0);
        _printersTile.Click += (_, _) => Select(1);
        _printersTile.Cursor = Cursors.Hand;
        _scaleTile.Click += (_, _) => Select(2);
        _scaleTile.Cursor = Cursors.Hand;
        AddRow(grid, tiles);
        _startService.Visible = false;
        AddRow(grid, Row(_startService));
        AddRow(grid, _healthProblem);
        return page;
    }

    private Control BuildPrinters()
    {
        var refresh = SecondaryButton("Refresh");
        refresh.Click += (_, _) => RefreshRequested?.Invoke(this, EventArgs.Empty);
        var (page, grid) = Page("Printers", Row(refresh, _showUnsupported));
        AddRow(grid, _printerList, SizeType.Percent, 100);
        AddRow(grid, _printerProblem);
        return page;
    }

    private Control BuildScales()
    {
        var (page, grid) = Page("Scales");
        AddRow(grid, Row(_port, _zero));
        var card = new Card();
        card.Padding = new Padding(12);
        var holder = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1, BackColor = Theme.Card, MinimumSize = new Size(0, 290), Margin = Padding.Empty };
        holder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        holder.RowStyles.Add(new RowStyle(SizeType.Absolute, 290));
        holder.Controls.Add(_dial, 0, 0);
        card.Add(holder);
        card.Margin = new Padding(0, 12, 0, 8);
        AddRow(grid, card);
        AddRow(grid, _scaleNote);
        return page;
    }

    private static Control BuildLogs()
    {
        var page = new Panel { BackColor = Theme.Window, Padding = new Padding(12, 12, 4, 4) };
        var card = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card, Padding = new Padding(8) };
        card.Controls.Add(new LogsPanel());
        page.Controls.Add(card);
        page.Controls.Add(new Label { Text = "Logs", Font = Theme.Title, Dock = DockStyle.Top, Height = 44 });
        return page;
    }

    private Control BuildAbout()
    {
        var (page, grid) = Page("About");
        var updates = AccentButton("Check for updates");
        updates.Click += (_, _) => CheckForUpdatesRequested?.Invoke(this, EventArgs.Empty);
        var logs = SecondaryButton("Open log folder");
        logs.Click += (_, _) => OpenFolder(LogReader.ServiceFolder);
        _tips.SetToolTip(logs, "Service: " + LogReader.ServiceFolder + "\nTray: " + TrayLog.Folder);
        var site = new LinkLabel { Text = "freightdesk.online", AutoSize = true, LinkColor = Theme.Accent };
        site.LinkClicked += (_, _) => OpenFolder("https://freightdesk.online");
        AddRow(grid, new Card(AppInfo.ProductName).Add(KeyValues(
                ("Version", ValueLabel(AppInfo.Version)),
                ("Publisher", ValueLabel("Eniture Technology")),
                ("Website", site)))
            .Add(Row(updates, logs)));
        var keeps = new Label { Text = "Closing this window keeps it in the tray.", ForeColor = Theme.Muted, AutoSize = true, Margin = new Padding(2, 4, 0, 0) };
        _tips.SetToolTip(keeps, "\"Exit\" in the tray menu closes only the icon. Printing and scales keep working in the background service.");
        AddRow(grid, keeps);
        return page;
    }

    // ------------------------------------------------------------------ data

    public void Apply(StatusSnapshot s)
    {
        _last = s;
        var h = s.Health;
        var running = s.Service == ServiceState.Running;
        var healthy = running && s.PortListening && h is not null;
        _overall.Set(healthy ? PillKind.Good : running ? PillKind.Warn : PillKind.Bad, healthy ? "Running" : running ? "Needs attention" : StatusText.Service(s.Service));
        _updated.Text = "Updated " + s.At.ToString("T", CultureInfo.CurrentCulture);

        _serviceTile.Set(running ? (healthy ? PillKind.Good : PillKind.Warn) : s.Service is ServiceState.Starting or ServiceState.Stopping ? PillKind.Warn : PillKind.Bad,
            StatusText.Service(s.Service).TrimEnd('…'));
        _tips.SetToolTip(_serviceTile, h is null
            ? StatusText.Listening(s)
            : string.Create(CultureInfo.CurrentCulture,
                $"{StatusText.Listening(s)}\nAgent {h.Version}, up {AppInfo.FormatUptime(h.UptimeSeconds)}\nPrints today: {h.PrintsToday} (queued {h.QueueDepth})\nOrigin check: {h.OriginMode}"));
        _startService.Visible = s.Service == ServiceState.Stopped;
        SetNote(_healthProblem, s.HealthProblem ?? (running && !s.PortListening ? $"Port {AppInfo.Port} is not open yet. See Logs." : null));

        if (s.Printers is not null) ApplyPrinters(s);
        ApplyScales(s);
    }

    private void ApplyPrinters(StatusSnapshot s)
    {
        var def = TestPage.DefaultPrinter();
        var rows = s.Printers!;
        var unsupported = rows.Count(p => p.VisibleToService == false);
        var ready = rows.Count(p => p.VisibleToService == true);
        if (ready > 0) _printersTile.Set(PillKind.Good, $"{ready} ready");
        else if (rows.Count > 0 && unsupported == 0) _printersTile.Set(PillKind.Warn, "Unknown"); // service not reachable
        else _printersTile.Set(PillKind.Bad, "None");
        _tips.SetToolTip(_printersTile, rows.Count == 0 ? "No printers installed."
            : ready == 0 && unsupported == 0 ? "The service is not reachable, so printer access is unknown."
            : $"{ready} printer(s) FreightDesk can print to" + (unsupported > 0 ? $", {unsupported} unsupported" : "") + (def is null ? "" : $"\nDefault: {def}"));
        _showUnsupported.Text = unsupported == 0 ? "Show unsupported" : $"Show unsupported ({unsupported})";
        _showUnsupported.Visible = unsupported > 0;
        var shown = rows.Where(p => _showUnsupported.Checked || p.VisibleToService != false)
            .OrderByDescending(p => string.Equals(p.Name, def, StringComparison.OrdinalIgnoreCase)).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        _printerList.SuspendLayout();
        foreach (Control c in _printerList.Controls) c.Dispose();
        _printerList.Controls.Clear();
        for (var i = shown.Count - 1; i >= 0; i--) // Dock = Top stacks in reverse
        {
            var p = shown[i];
            var card = new PrinterCard(p.Name, string.Equals(p.Name, def, StringComparison.OrdinalIgnoreCase), p.VisibleToService != false, TestPrint);
            _tips.SetToolTip(card, p.VisibleToService switch
            {
                true => "FreightDesk can print to this printer.",
                false => "Not available to the FreightDesk service (installed only in your Windows session).",
                null => "Unknown: the service is not reachable.",
            });
            _printerList.Controls.Add(card);
        }
        _printerList.ResumeLayout();
        SetNote(_printerProblem, shown.Count == 0 ? "No printers installed." : s.PrinterProblem);
    }

    private void ApplyScales(StatusSnapshot s)
    {
        _portNames = ComPortNames.Read();
        var detected = (s.Health?.Scales ?? []).ToDictionary(x => x.Port, StringComparer.OrdinalIgnoreCase);
        var ports = s.ComPorts.Union(detected.Keys, StringComparer.OrdinalIgnoreCase)
            .Where(p => !IsSimulator(p))
            .OrderByDescending(detected.ContainsKey).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        var items = ports.Select(p => new PortItem(p, _portNames.TryGetValue(p, out var n) ? n : detected.TryGetValue(p, out var d) ? d.Description ?? p : p)).ToList();

        var current = (_port.SelectedItem as PortItem)?.Port ?? _live.Port;
        if (!items.SequenceEqual(_port.Items.Cast<PortItem>()))
        {
            _port.BeginUpdate();
            _port.Items.Clear();
            foreach (var i in items) _port.Items.Add(i);
            _port.EndUpdate();
        }
        if (_port.SelectedItem is null && items.Count > 0)
        {
            var pick = items.FirstOrDefault(i => string.Equals(i.Port, current, StringComparison.OrdinalIgnoreCase))
                ?? items.FirstOrDefault(i => detected.TryGetValue(i.Port, out var d) && d.IsDefault)
                ?? items.FirstOrDefault(i => detected.ContainsKey(i.Port))
                ?? items.FirstOrDefault(i => i.Name.Contains("Virtual Scale", StringComparison.OrdinalIgnoreCase))
                ?? items[0];
            _port.SelectedItem = pick;
        }
        _port.Enabled = items.Count > 0;
        if (items.Count == 0) ShowNoWeight("No COM ports");
        SetNote(_scaleNote, s.Health is null ? "Service not reachable." : null);
        if (_lastWeight is null && items.Count > 0 && !_live.Active) _scaleTile.Set(PillKind.Neutral, "No data");
        UpdateLive();
    }

    /// <summary>The simulator end of a com0com test pair is never a scale (2.0.4).</summary>
    private bool IsSimulator(string port) =>
        _portNames.TryGetValue(port, out var n) && n.Contains("Scale Simulator", StringComparison.OrdinalIgnoreCase);

    private void StartLive(string port)
    {
        _lastWeight = null;
        if (!string.Equals(port, _zeroPort, StringComparison.OrdinalIgnoreCase)) ClearZero();
        ShowNoWeight("Connecting");
        _tips.SetToolTip(_port, _portNames.TryGetValue(port, out var n) ? n : port);
        _live.Start(port);
        UpdateLive();
    }

    private void UpdateLive()
    {
        // The Overview's scale tile and the Scales dial show the live weight. While the window is hidden, keep reading
        // only when the service already lists a scale, so the tray tooltip can show the weight.
        var wanted = Visible ? _page is 0 or 2 : _last?.Health?.Scales is { Count: > 0 };
        if (!wanted)
        {
            _live.Stop();
            SetWeightText(null);
        }
        else if (_port.SelectedItem is PortItem p) _live.Start(p.Port);
    }

    private void ShowWeight(LiveWeight w)
    {
        if (!string.Equals(w.Port, _live.Port, StringComparison.OrdinalIgnoreCase)) return;
        _lastWeight = w;
        if (w.Weight is not null && w.Error is null && decimal.TryParse(w.Weight, NumberStyles.Number, CultureInfo.InvariantCulture, out var raw))
        {
            var decimals = w.Weight.Contains('.', StringComparison.Ordinal) ? w.Weight.Length - w.Weight.IndexOf('.', StringComparison.Ordinal) - 1 : 0;
            var value = raw - _zeroOffset;
            var text = value.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture);
            var kind = w.Stable ? PillKind.Good : PillKind.Warn;
            var status = (w.Stable ? "Stable" : "In motion") + (_zeroOffset != 0 ? " · zeroed" : "");
            _dial.Set(value, text, w.Unit ?? "", kind, status);
            _scaleTile.Set(kind, $"{text} {w.Unit}");
            SetWeightText($"{text} {w.Unit}");
            _zero.Enabled = true;
            return;
        }
        ShowNoWeight(w.Error switch
        {
            "SCALE_CONNECTING" => "Connecting",
            "SERVICE_UNREACHABLE" => "Service not reachable",
            "SCALE_TIMEOUT" or "NO_DATA" or null => "No data",
            "SCALE_NOT_FOUND" => "Port not found",
            "SCALE_PORT_BUSY" or "SCALE_BUSY" => "Port in use",
            var e => e,
        }, w.Error is "SERVICE_UNREACHABLE" ? PillKind.Bad : PillKind.Neutral);
    }

    private void ShowNoWeight(string status, PillKind kind = PillKind.Neutral)
    {
        _dial.Set(null, "--", "", kind, status);
        _scaleTile.Set(kind, status == "Connecting" ? "…" : "No data");
        _tips.SetToolTip(_scaleTile, (_port.SelectedItem as PortItem)?.Name + " · " + status);
        _zero.Enabled = _zeroOffset != 0;
        SetWeightText(null);
    }

    private void SetWeightText(string? text)
    {
        if (text == WeightText) return;
        WeightText = text;
        WeightChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ToggleZero()
    {
        if (_zeroOffset != 0)
        {
            ClearZero();
        }
        else if (_lastWeight?.Weight is { } wt && decimal.TryParse(wt, NumberStyles.Number, CultureInfo.InvariantCulture, out var v))
        {
            _zeroOffset = v;
            _zeroPort = _lastWeight.Port;
            _zero.Text = "Clear zero";
        }
        if (_lastWeight is not null) ShowWeight(_lastWeight);
    }

    private void ClearZero()
    {
        _zeroOffset = 0;
        _zeroPort = null;
        _zero.Text = "Zero";
    }

    private void TestPrint(string printer)
    {
        try
        {
            TestPage.Print(printer);
            TrayLog.Info($"Test page sent to {printer}");
        }
        catch (Exception ex) when (ex is System.Drawing.Printing.InvalidPrinterException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"Could not print to {printer}.\n\n{ex.Message}", AppInfo.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static void OpenFolder(string folder)
    {
        try
        {
            if (!folder.StartsWith("http", StringComparison.OrdinalIgnoreCase)) Directory.CreateDirectory(folder);
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            TrayLog.Warn($"Could not open {folder}: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ helpers

    private sealed record PortItem(string Port, string Name)
    {
        public override string ToString() => Name;
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = Padding.Empty, BackColor = Color.Transparent };
        foreach (var c in controls) c.Margin = new Padding(0, 0, 10, 0);
        p.Controls.AddRange(controls);
        return p;
    }

    private static TableLayoutPanel KeyValues(params (string Key, Control Value)[] rows)
    {
        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8), BackColor = Theme.Card };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < rows.Length; i++)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label { Text = rows[i].Key, ForeColor = Theme.Muted, AutoSize = true, Margin = new Padding(0, 5, 12, 5) }, 0, i);
            rows[i].Value.Margin = new Padding(0, 5, 0, 5);
            grid.Controls.Add(rows[i].Value, 1, i);
        }
        return grid;
    }

    private static Button AccentButton(string text)
    {
        var b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Theme.Accent, ForeColor = Color.White, Padding = new Padding(10, 4, 10, 4), Cursor = Cursors.Hand };
        b.FlatAppearance.BorderSize = 0;
        return b;
    }

    private static Button SecondaryButton(string text)
    {
        var b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Text, Padding = new Padding(10, 2, 10, 2), Cursor = Cursors.Hand };
        b.FlatAppearance.BorderColor = Theme.Border;
        return b;
    }

    private static Label ValueLabel(string text = "") => new() { Text = text, AutoSize = true, ForeColor = Theme.Text };
    private static Label MutedLabel() => new() { AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(0, 4, 0, 0) };

    private static Label NoteLabel(Color color) => new()
    {
        AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = color, Margin = new Padding(0, 6, 0, 0), Visible = false,
    };

    private static void SetNote(Label label, string? text)
    {
        label.Text = text ?? "";
        label.Visible = !string.IsNullOrEmpty(text);
    }
}
