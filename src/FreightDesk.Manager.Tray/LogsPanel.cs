using System.Globalization;
using System.Text;

namespace FreightDesk.Manager.Tray;

/// <summary>
/// Logs tab: live service + tray log entries with level filter, search, copy, clear, open folder and export.
/// 2.0.4: a coloured dot instead of a Level column, short source names (Scale, Printer, Service, Socket, Update, Tray)
/// and consecutive repeats collapsed into one row ("×N"); the full source and message are in the row tooltip.
/// </summary>
internal sealed class LogsPanel : UserControl
{
    private readonly LogReader _reader = new();
    private readonly List<LogEntry> _all = [];
    private readonly ListView _list = new()
    {
        View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, VirtualMode = true, HideSelection = false, ShowItemToolTips = true,
        BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable,
    };
    private readonly ImageList _dots = Dots();
    private readonly ComboBox _level = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
    private readonly TextBox _search = new() { Width = 200, PlaceholderText = "Search" };
    private readonly CheckBox _follow = new() { Text = "Follow", Checked = true, AutoSize = true, Margin = new Padding(6, 6, 3, 0) };
    private readonly Label _status = new() { AutoSize = true, ForeColor = SystemColors.GrayText };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private List<(LogEntry Entry, int Count, int Index)> _view = [];
    private DateTimeOffset _clearedAt = DateTimeOffset.MinValue;

    public LogsPanel()
    {
        Dock = DockStyle.Fill;
        _level.Items.AddRange(["All (incl. debug)", "Info and above", "Warning and above", "Error only"]);
        _level.SelectedIndex = 1;
        _level.SelectedIndexChanged += (_, _) => ApplyFilter();
        _search.TextChanged += (_, _) => ApplyFilter();

        _list.SmallImageList = _dots;
        foreach (var (t, w) in new[] { ("Time", 130), ("Source", 80), ("Message", 500) }) _list.Columns.Add(t, w);
        _list.RetrieveVirtualItem += (_, e) =>
        {
            var (x, count, _) = _view[e.ItemIndex];
            var message = x.Message.Replace(Environment.NewLine, "  |  ", StringComparison.Ordinal);
            e.Item = new ListViewItem([x.Time.ToString("MM-dd HH:mm:ss", CultureInfo.CurrentCulture), ShortSource(x.Source),
                count > 1 ? string.Create(CultureInfo.CurrentCulture, $"{message}  (\u00D7{count})") : message])
            {
                ImageIndex = Rank(x.Level),
                ForeColor = x.Level == "Debug" ? SystemColors.GrayText : SystemColors.WindowText,
                ToolTipText = $"{x.Level} · {x.Source}{(count > 1 ? string.Create(CultureInfo.CurrentCulture, $" · repeated {count} times") : "")}\n{Wrap(x.Message)}",
            };
        };
        _list.KeyDown += (_, e) => { if (e.Control && e.KeyCode == Keys.C) Copy(); };
        _list.Resize += (_, _) => _list.Columns[2].Width = Math.Max(200, _list.ClientSize.Width - 214);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(4) };
        bar.Controls.Add(new Label { Text = "Level:", AutoSize = true, Margin = new Padding(3, 7, 0, 0) });
        bar.Controls.Add(_level);
        bar.Controls.Add(_search);
        bar.Controls.Add(_follow);
        bar.Controls.Add(Btn("Copy", Copy));
        bar.Controls.Add(Btn("Clear view", () => { _clearedAt = DateTimeOffset.Now; ApplyFilter(); }));
        bar.Controls.Add(Btn("Open log folder", OpenFolder));
        bar.Controls.Add(Btn("Export logs (zip)...", Export));

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(4) };
        bottom.Controls.Add(_status);

        Controls.Add(_list);
        Controls.Add(bar);
        Controls.Add(bottom);

        _timer.Tick += (_, _) => Poll();
        VisibleChanged += (_, _) =>
        {
            if (Visible) { Poll(); _timer.Start(); }
            else _timer.Stop();
        };
    }

    private static Button Btn(string text, Action a)
    {
        var b = new Button { Text = text, AutoSize = true };
        b.Click += (_, _) => a();
        return b;
    }

    private void Poll()
    {
        var fresh = _reader.ReadNew();
        if (fresh.Count > 0)
        {
            _all.AddRange(fresh);
            _all.Sort((a, b) => a.Time.CompareTo(b.Time));
            if (_all.Count > LogReader.MaxEntries) _all.RemoveRange(0, _all.Count - LogReader.MaxEntries);
            ApplyFilter();
        }
        else if (_reader.LastError is not null)
        {
            _status.Text = _reader.LastError;
        }
    }

    private void ApplyFilter()
    {
        var min = _level.SelectedIndex switch { 0 => 0, 1 => 1, 2 => 2, _ => 3 };
        var q = _search.Text.Trim();
        var matches = _all.Where(e => e.Time >= _clearedAt && Rank(e.Level) >= min &&
            (q.Length == 0 || e.Message.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Source.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
        _view = Collapse(matches);
        _list.VirtualListSize = _view.Count;
        _list.Invalidate();
        if (_follow.Checked && _view.Count > 0) _list.EnsureVisible(_view.Count - 1);
        _status.Text = _reader.LastError ?? string.Create(CultureInfo.CurrentCulture,
            $"{_view.Count} rows ({_all.Count} entries)");
    }

    internal static List<(LogEntry Entry, int Count, int Index)> Collapse(IReadOnlyList<LogEntry> entries) => LogView.Collapse(entries);

    internal static string ShortSource(string source) => LogView.ShortSource(source);

    private static string Wrap(string s) => s.Length <= 600 ? s : s[..600] + "…";

    private static ImageList Dots()
    {
        var list = new ImageList { ImageSize = new Size(16, 24), ColorDepth = ColorDepth.Depth32Bit };
        foreach (var c in new[] { Color.FromArgb(160, 160, 160), Color.FromArgb(16, 140, 16), Color.FromArgb(225, 150, 0), Color.FromArgb(205, 38, 38) })
        {
            var bmp = new Bitmap(16, 24);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var b = new SolidBrush(c);
                g.FillEllipse(b, 4, 8, 8, 8);
            }
            list.Images.Add(bmp);
        }
        return list;
    }

    private static int Rank(string level) => LogView.Rank(level);

    private void Copy()
    {
        var rows = _list.SelectedIndices.Count > 0 ? _list.SelectedIndices.Cast<int>().Select(i => _view[i]).ToList() : _view;
        var sb = new StringBuilder();
        foreach (var (e, count, _) in rows) sb.Append(CultureInfo.InvariantCulture, $"{e.Time:yyyy-MM-dd HH:mm:ss.fff zzz}\t{e.Level}\t{e.Source}\t{e.Message}{(count > 1 ? string.Create(CultureInfo.InvariantCulture, $" (x{count})") : "")}").AppendLine();
        if (sb.Length > 0) Clipboard.SetText(sb.ToString());
    }

    private void OpenFolder()
    {
        var folder = Directory.Exists(LogReader.ServiceFolder) ? LogReader.ServiceFolder : TrayLog.Folder;
        try
        {
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            TrayLog.Warn($"Could not open {folder}: {ex.Message}");
        }
    }

    private void Export()
    {
        using var dlg = new SaveFileDialog
        {
            Filter = "Zip archive (*.zip)|*.zip",
            FileName = string.Create(CultureInfo.InvariantCulture, $"FreightDeskManager-logs-{DateTime.Now:yyyyMMdd-HHmm}.zip"),
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            LogReader.ExportZip(dlg.FileName);
            MessageBox.Show(FindForm(), "Logs saved to\n" + dlg.FileName, AppInfo.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(FindForm(), "Could not save the logs.\n\n" + ex.Message, AppInfo.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _dots.Dispose();
        }
        base.Dispose(disposing);
    }
}
