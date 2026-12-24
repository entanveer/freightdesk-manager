using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>Background and window log with level filter, search, copy, clear and export.</summary>
internal sealed class LogsPage : DockPanel
{
    internal sealed record LogRow(LogEntry Entry, int Count);

    private readonly LogReader _reader = new();
    private readonly List<LogEntry> _all = [];
    private readonly ComboBox _level = new() { ItemsSource = new[] { "All (incl. debug)", "Info and above", "Warning and above", "Error only" }, SelectedIndex = 1, Width = 170 };
    private readonly TextBox _search = new() { PlaceholderText = "Search", Width = 170 };
    private readonly CheckBox _follow = new() { Content = "Follow", IsChecked = true };
    private readonly TextBlock _status = Ui.Label("", 12, false, Ui.Muted);
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple, Background = Brushes.Transparent };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private DateTimeOffset _clearedAt = DateTimeOffset.MinValue;

    public LogsPage()
    {
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var c in new Control[] { _level, _search, _follow, Ui.Button("Copy", Copy), Ui.Button("Clear view", () => { _clearedAt = DateTimeOffset.Now; Filter(); }),
                     Ui.Button("Open log folder", () => Shell.Open(LogReader.ServiceFolder)), Ui.Button("Export logs…", Export) })
        {
            c.Margin = new Thickness(0, 0, 8, 6);
            bar.Children.Add(c);
        }
        _list.ItemTemplate = new FuncDataTemplate<LogRow>((row, _) => row is null ? null : View(row));
        SetDock(bar, Dock.Top);
        SetDock(_status, Dock.Bottom);
        _status.Margin = new Thickness(2, 8, 0, 0);
        Children.AddRange([bar, _status, Ui.CardOf(_list, 4)]);
        _level.SelectionChanged += (_, _) => Filter();
        _search.TextChanged += (_, _) => Filter();
        _timer.Tick += (_, _) => Poll();
    }

    /// <summary>Reads new entries only while the page is on screen.</summary>
    public void SetActive(bool active)
    {
        if (active == _timer.IsEnabled) return;
        _timer.IsEnabled = active;
        if (active) Poll();
    }

    private static Grid View(LogRow row)
    {
        var (e, count) = row;
        var message = Ui.Label(e.Message.ReplaceLineEndings("  |  ") + (count > 1 ? $"  (×{count})" : ""), 12);
        message.TextWrapping = TextWrapping.NoWrap;
        message.TextTrimming = TextTrimming.CharacterEllipsis;
        var dot = new Ellipse { Width = 8, Height = 8, Fill = Ui.Front(LogView.Rank(e.Level) switch { 3 => PillKind.Bad, 2 => PillKind.Warn, 1 => PillKind.Good, _ => PillKind.Neutral }) };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("20,110,64,*") };
        Control[] cells = [dot, Ui.Label(e.Time.ToString("MM-dd HH:mm:ss", CultureInfo.CurrentCulture), 12, false, Ui.Muted), Ui.Label(LogView.ShortSource(e.Source), 12, false, Ui.Muted), message];
        for (var i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn(cells[i], i);
            grid.Children.Add(cells[i]);
        }
        ToolTip.SetTip(grid, $"{e.Level} · {e.Source}\n{(e.Message.Length > 600 ? e.Message[..600] + "…" : e.Message)}");
        return grid;
    }

    private void Poll()
    {
        var fresh = _reader.ReadNew();
        if (fresh.Count > 0) Add(fresh);
        else if (_reader.LastError is not null) _status.Text = _reader.LastError;
    }

    internal void Add(IEnumerable<LogEntry> entries)
    {
        _all.AddRange(entries);
        _all.Sort((a, b) => a.Time.CompareTo(b.Time));
        if (_all.Count > LogReader.MaxEntries) _all.RemoveRange(0, _all.Count - LogReader.MaxEntries);
        Filter();
    }

    private void Filter()
    {
        var q = _search.Text?.Trim() ?? "";
        var rows = LogView.Collapse(_all.Where(e => e.Time >= _clearedAt && LogView.Rank(e.Level) >= _level.SelectedIndex &&
            (q.Length == 0 || e.Message.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Source.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList())
            .Select(r => new LogRow(r.Entry, r.Count)).ToList();
        _list.ItemsSource = rows;
        if (_follow.IsChecked == true && rows.Count > 0) _list.ScrollIntoView(rows[^1]);
        _status.Text = _reader.LastError ?? string.Create(CultureInfo.CurrentCulture, $"{rows.Count} rows ({_all.Count} entries)");
    }

    private async void Copy()
    {
        var rows = _list.SelectedItems is { Count: > 0 } picked ? picked.Cast<LogRow>().OrderBy(r => r.Entry.Time) : _list.Items.Cast<LogRow>();
        var text = new StringBuilder();
        foreach (var (e, count) in rows)
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{e.Time:yyyy-MM-dd HH:mm:ss.fff zzz}\t{e.Level}\t{e.Source}\t{e.Message}{(count > 1 ? $" (x{count})" : "")}"));
        if (text.Length > 0 && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text.ToString());
    }

    private async void Export()
    {
        if (TopLevel.GetTopLevel(this) is not Window window) return;
        try
        {
            var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = string.Create(CultureInfo.InvariantCulture, $"FreightDeskManager-logs-{DateTime.Now:yyyyMMdd-HHmm}.zip"),
                DefaultExtension = "zip",
            });
            if (file?.TryGetLocalPath() is not { } path) return;
            await Task.Run(() => LogReader.ExportZip(path));
            await Dialog.ShowAsync(window, "Logs saved", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialog.ShowAsync(window, "Could not save the logs", ex.Message);
        }
    }
}
