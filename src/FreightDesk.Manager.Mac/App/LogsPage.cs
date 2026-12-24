using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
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

    private const string Columns = "26,118,72,*";
    private readonly LogReader _reader = new();
    private readonly List<LogEntry> _all = [];
    private ObservableCollection<LogRow> _rows = [];
    private readonly ComboBox _level = new() { ItemsSource = new[] { "All Messages", "Info", "Warnings", "Errors" }, SelectedIndex = 1, Width = 128, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _search = new() { PlaceholderText = "Search", Width = 170, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center };
    private readonly MenuItem _follow = new() { Header = "Follow New Entries", ToggleType = MenuItemToggleType.CheckBox, IsChecked = true };
    private readonly TextBlock _status = Ui.Label("", 11, FontWeight.Normal, Ui.Muted).Digits().OneLine();
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple, Background = Brushes.Transparent, BorderThickness = default, Padding = default, ItemContainerTheme = Ui.ListRow(25, 0, default, default) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTimeOffset _clearedAt = DateTimeOffset.MinValue;
    private bool _reading;

    public LogsPage()
    {
        MenuItem Item(string text, Action click)
        {
            var i = new MenuItem { Header = text };
            i.Click += (_, _) => click();
            return i;
        }
        var more = Ui.IconButton(Ui.More, "More");
        more.Flyout = new MenuFlyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Items = { Item("Copy", Copy), Item("Clear View", Clear), _follow, new Separator(), Item("Show Log Folder in Finder", () => Shell.Open(LogReader.ServiceFolder)), Item("Export Logs…", Export) },
        };
        Avalonia.Automation.AutomationProperties.SetName(_level, "Level");
        Avalonia.Automation.AutomationProperties.SetName(_search, "Search");
        Tools = Ui.Row(8, _level, _search, more);

        _list.ItemsSource = _rows;
        _list.ItemTemplate = new FuncDataTemplate<LogRow>((row, _) => row is null ? null : View(row));
        _list.ContainerPrepared += (_, e) => e.Container.Classes.Set("odd", e.Index % 2 == 1);
        _list.ContainerIndexChanged += (_, e) => e.Container.Classes.Set("odd", e.NewIndex % 2 == 1);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);

        var header = new Border { Height = 26, BorderThickness = new Thickness(0, 1), Child = Cells(null, Small("Time"), Small("Source"), Small("Message")) }.With(Border.BorderBrushProperty, Ui.Line);
        var footer = new Border { Height = 26, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 0), Child = _status }.With(Border.BorderBrushProperty, Ui.Line);
        SetDock(header, Dock.Top);
        SetDock(footer, Dock.Bottom);
        Children.AddRange([header, footer, new Border { Child = _list }.With(Border.BackgroundProperty, Ui.Card)]);
        _level.SelectionChanged += (_, _) => Filter();
        _search.TextChanged += (_, _) => Filter();
        _timer.Tick += async (_, _) => await PollAsync();
    }

    public Control Tools { get; }

    public void FocusSearch()
    {
        _search.Focus(NavigationMethod.Tab);
        _search.SelectAll();
    }

    public void SelectAll() => _list.SelectAll();

    /// <summary>Reads new entries only while the page is on screen.</summary>
    public async void SetActive(bool active)
    {
        if (active == _timer.IsEnabled) return;
        _timer.IsEnabled = active;
        if (active) await PollAsync();
    }

    private static TextBlock Small(string text) => Ui.Label(text, 11, FontWeight.Medium, Ui.Muted);

    private static Grid Cells(params Control?[] cells)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(6, 0) };
        for (var i = 0; i < cells.Length; i++)
        {
            if (cells[i] is not { } c) continue;
            Grid.SetColumn(c, i);
            grid.Children.Add(c);
        }
        return grid;
    }

    private static Grid View(LogRow row)
    {
        var (e, count) = row;
        var dot = Ui.Dot(7).With(Shape.FillProperty, LogView.Rank(e.Level) switch { 3 => Ui.BadDot, 2 => Ui.WarnDot, 1 => Ui.GoodDot, _ => Ui.Muted });
        dot.HorizontalAlignment = HorizontalAlignment.Center;
        // No own colour on the texts, so they turn white on a selected row.
        TextBlock Cell(string text, double opacity = 1)
        {
            var t = Ui.Label(text, 12, FontWeight.Normal, null).Digits().OneLine();
            t.Opacity = opacity;
            return t;
        }
        var grid = Cells(dot, Cell(e.Time.ToString("MMM d, HH:mm:ss", CultureInfo.CurrentCulture), 0.6), Cell(LogView.ShortSource(e.Source), 0.6), Cell(e.Message.ReplaceLineEndings("  ") + (count > 1 ? $"  (×{count})" : "")));
        ToolTip.SetTip(grid, $"{e.Level} · {e.Source}\n{(e.Message.Length > 600 ? e.Message[..600] + "…" : e.Message)}");
        return grid;
    }

    private async Task PollAsync()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            var fresh = await Task.Run(_reader.ReadNew); // the first read can be megabytes
            if (fresh.Count > 0) Add(fresh);
            else if (_reader.LastError is not null) _status.Text = _reader.LastError;
        }
        finally
        {
            _reading = false;
        }
    }

    internal void Add(IEnumerable<LogEntry> entries)
    {
        _all.AddRange(entries);
        _all.Sort((a, b) => a.Time.CompareTo(b.Time));
        if (_all.Count > LogReader.MaxEntries) _all.RemoveRange(0, _all.Count - LogReader.MaxEntries);
        Filter();
    }

    private void Clear()
    {
        _clearedAt = DateTimeOffset.Now;
        Filter();
    }

    private void Filter()
    {
        var q = _search.Text?.Trim() ?? "";
        var rows = LogView.Collapse(_all.Where(e => e.Time >= _clearedAt && LogView.Rank(e.Level) >= _level.SelectedIndex &&
            (q.Length == 0 || e.Message.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Source.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList())
            .Select(r => new LogRow(r.Entry, r.Count)).ToList();
        if (!Update(_rows, rows)) _list.ItemsSource = _rows = new ObservableCollection<LogRow>(rows);
        if (_follow.IsChecked && _rows.Count > 0 && _list.SelectedItems is not { Count: > 0 }) _list.ScrollIntoView(_rows.Count - 1);
        _status.Text = _reader.LastError ?? string.Create(CultureInfo.CurrentCulture, $"{rows.Count:N0} of {_all.Count:N0} entries");
    }

    /// <summary>
    /// Keeps the rows that stay the same, so the list neither flickers nor loses its selection when entries arrive.
    /// Returns false, changing nothing, when so much differs that a new list is quicker.
    /// </summary>
    internal static bool Update<T>(ObservableCollection<T> shown, List<T> wanted)
    {
        const int few = 200;
        var dropped = wanted.Count == 0 ? 0 : Math.Max(0, shown.IndexOf(wanted[0])); // a full log loses its oldest entries
        var same = 0;
        while (dropped + same < shown.Count && same < wanted.Count && Equals(shown[dropped + same], wanted[same])) same++;
        if (shown.Count - same + wanted.Count - same > few) return false;
        for (var i = 0; i < dropped; i++) shown.RemoveAt(0);
        while (shown.Count > same) shown.RemoveAt(shown.Count - 1);
        for (var i = same; i < wanted.Count; i++) shown.Add(wanted[i]);
        return true;
    }

    public async void Copy()
    {
        var rows = _list.SelectedItems is { Count: > 0 } picked ? picked.Cast<LogRow>().OrderBy(r => r.Entry.Time) : _rows.AsEnumerable();
        var text = new StringBuilder();
        foreach (var (e, count) in rows)
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{e.Time:yyyy-MM-dd HH:mm:ss.fff zzz}\t{e.Level}\t{e.Source}\t{e.Message}{(count > 1 ? $" (x{count})" : "")}"));
        if (text.Length > 0 && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text.ToString());
    }

    public async void Export()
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
            if (await Dialog.ShowAsync(window, "Logs exported", $"Saved as {System.IO.Path.GetFileName(path)}. You can send this file to FreightDesk support.", "Show in Finder", "Done")) Shell.Reveal(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialog.ShowAsync(window, "Could not save the logs", ex.Message, warning: true);
        }
    }
}
