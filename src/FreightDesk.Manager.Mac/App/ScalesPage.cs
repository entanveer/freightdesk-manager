using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>The live weight of one scale.</summary>
internal sealed class ScalesPage : UserControl
{
    private sealed record PortItem(string Port, string Name)
    {
        public override string ToString() => Name;
    }

    private readonly ComboBox _port = new() { MinWidth = 280, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly WeightGauge _gauge = new();
    private readonly Button _zero, _copy;
    private readonly TextBlock _com = Ui.Label("", 13, FontWeight.Normal, Ui.Muted).Digits();
    private readonly StackPanel _empty;
    private readonly ScrollViewer _body;
    private readonly ScaleLiveReader _live = new();
    private LiveWeight? _last;
    private decimal _zeroOffset;

    public ScalesPage()
    {
        _zero = Ui.Button("Zero", ToggleZero);
        ToolTip.SetTip(_zero, "Shows the weight relative to now. The scale itself is not changed.");
        _zero.HorizontalAlignment = HorizontalAlignment.Center;
        _zero.IsEnabled = false;
        _copy = Ui.Button("Copy", Copy);
        var help = Ui.Label("In FreightDesk Online, open Scale Settings and choose this scale. If it is not listed there, enter the port shown here.", 12, FontWeight.Normal, Ui.Muted);
        help.Margin = new Thickness(2, -6, 2, 0);
        _body = Ui.Scroll(Ui.Group(Ui.Line2(Ui.Label("Scale"), _port), new StackPanel { Margin = new Thickness(0, 18, 0, 16), Spacing = 2, Children = { _gauge, _zero } }, Ui.Line2(Ui.Label("Port in FreightDesk Online"), Ui.Row(10, _com, _copy))), help);
        _empty = Ui.Empty(Ui.Scale, "#FF9500", "No Scale Connected", "Connect a USB or serial scale to this Mac and turn it on. It appears here by itself.");
        _body.IsVisible = false;
        Content = new Panel { Children = { _body, _empty } };
        _port.SelectionChanged += (_, _) => { if (_port.SelectedItem is PortItem p) Choose(p.Port); };
        _live.Reading += w => Dispatcher.UIThread.Post(() => ShowWeight(w));
    }

    /// <summary>For the Overview: colour, value and a line below it.</summary>
    public event Action<PillKind, string, string>? Changed;

    /// <summary>The weight now shown, for the menu bar.</summary>
    public string? WeightText { get; private set; }

    /// <summary>True while this page holds one of the service's connections itself.</summary>
    public bool Reading => _live.Active;

    private string? Port => (_port.SelectedItem as PortItem)?.Port;

    public void Apply(StatusSnapshot s)
    {
        var names = StatusProbe.ConnectedPorts().ToDictionary(r => r.Com, r => $"{r.Name ?? "USB serial device"} ({r.Com})");
        var detected = (s.Health?.Scales ?? []).DistinctBy(x => x.Port).ToDictionary(x => x.Port, StringComparer.OrdinalIgnoreCase);
        var items = s.ComPorts.Union(detected.Keys, StringComparer.OrdinalIgnoreCase).OrderByDescending(detected.ContainsKey).ThenBy(p => p.Length).ThenBy(p => p, StringComparer.Ordinal)
            .Select(p => new PortItem(p, names.TryGetValue(p, out var n) ? n : detected.TryGetValue(p, out var d) ? d.Description ?? p : p)).ToList();
        if (_port.ItemsSource is not List<PortItem> shown || !shown.SequenceEqual(items))
        {
            var current = Port ?? _live.Port;
            _port.ItemsSource = items;
            _port.SelectedItem = items.Find(i => i.Port == current) ?? items.Find(i => detected.TryGetValue(i.Port, out var d) && d.IsDefault) ?? items.FirstOrDefault();
        }
        (_body.IsVisible, _empty.IsVisible) = (items.Count > 0, items.Count == 0);
        if (items.Count > 0) return;
        Stop();
        _last = null;
        ClearZero();
        ShowNoWeight("No scale connected");
    }

    /// <summary>Reads the scale only while someone can see the weight; otherwise other programs can use the port.</summary>
    public void SetActive(bool active)
    {
        if (active && MainWindow.Live && Port is { } port) _live.Start(port);
        else if (!active) Stop();
    }

    private void Stop()
    {
        _live.Stop();
        SetText(null);
    }

    private void Choose(string port)
    {
        _com.Text = port;
        if (port == _live.Port) return;
        _last = null;
        ClearZero();
        ShowNoWeight("Connecting");
        if (_live.Active) _live.Start(port);
    }

    internal void ShowWeight(LiveWeight w)
    {
        if (!string.Equals(w.Port, Port, StringComparison.OrdinalIgnoreCase)) return;
        _last = w;
        if (w.Weight is { } raw && w.Error is null && decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var weight))
        {
            var point = raw.IndexOf('.', StringComparison.Ordinal);
            var value = weight - _zeroOffset;
            var text = value.ToString("F" + (point < 0 ? 0 : raw.Length - point - 1).ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture);
            var kind = w.Stable ? PillKind.Good : PillKind.Warn;
            var status = (w.Stable ? "Stable" : "In motion") + (_zeroOffset != 0 ? " · zeroed" : "");
            _gauge.Set(value, text, w.Unit ?? "", kind, status);
            _zero.IsEnabled = true;
            SetText($"{text} {w.Unit}");
            Changed?.Invoke(kind, $"{text} {w.Unit}", status);
            return;
        }
        ShowNoWeight(w.Error switch
        {
            "SCALE_CONNECTING" => "Connecting",
            "SERVICE_UNREACHABLE" => "Service not reachable",
            "SCALE_NOT_FOUND" => "Scale not found",
            "SCALE_BUSY" or "SCALE_PORT_BUSY" => "In use by another program",
            "SCALE_DISCONNECTED" => "Disconnected",
            "PARSER_MISMATCH" => "Unknown data from this device",
            "SETTINGS_CONFLICT" => "In use with other settings",
            null => w.Status switch { "over_weight" => "Over capacity", "fault" => "Scale fault", _ => "No data" },
            _ => "No data",
        }, w.Error == "SERVICE_UNREACHABLE" ? PillKind.Bad : PillKind.Neutral);
    }

    private void ShowNoWeight(string status, PillKind kind = PillKind.Neutral)
    {
        _gauge.Set(null, "– –", "", kind, status);
        _zero.IsEnabled = _zeroOffset != 0;
        SetText(null);
        var none = status == "No scale connected";
        Changed?.Invoke(kind, none ? "None" : status == "Connecting" ? "…" : "No data", none ? "Connect one to see its weight" : status);
    }

    private void SetText(string? text) => WeightText = text;

    private void ToggleZero()
    {
        if (_zeroOffset != 0) ClearZero();
        else if (decimal.TryParse(_last?.Weight, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v != 0) (_zeroOffset, _zero.Content) = (v, "Clear Zero");
        if (_last is not null) ShowWeight(_last);
    }

    private void ClearZero() => (_zeroOffset, _zero.Content) = (0, "Zero");

    private async void Copy()
    {
        if (Port is not { } port || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(port);
        _copy.Content = "Copied ✓";
        await Task.Delay(1500);
        _copy.Content = "Copy";
    }
}

/// <summary>A 270-degree gauge that glides to each new weight.</summary>
internal sealed class WeightGauge : Panel
{
    private readonly GaugeArc _arc = new() { Width = 236, Height = 236 };
    private readonly TextBlock _value = Ui.Label("– –", 46, FontWeight.SemiBold).Digits(), _unit = Ui.Label("", 16, FontWeight.Normal, Ui.Muted), _status = Ui.Label("", 13, FontWeight.Medium, Ui.Muted);
    private readonly TextBlock _low = Ui.Label("0", 11, FontWeight.Normal, Ui.Muted).Digits(), _high = Ui.Label("", 11, FontWeight.Normal, Ui.Muted).Digits();

    public WeightGauge()
    {
        (Width, Height, HorizontalAlignment) = (236, 222, HorizontalAlignment.Center);
        (_arc.VerticalAlignment, _arc.HorizontalAlignment) = (VerticalAlignment.Top, HorizontalAlignment.Center);
        var middle = Ui.Column(0, _value, _unit, _status);
        middle.Margin = new Thickness(0, 14, 0, 0);
        _status.Margin = new Thickness(0, 10, 0, 0);
        foreach (var c in middle.Children) c.HorizontalAlignment = HorizontalAlignment.Center;
        foreach (var (t, x) in new[] { (_low, -1), (_high, 1) })
        {
            (t.VerticalAlignment, t.HorizontalAlignment) = (VerticalAlignment.Bottom, HorizontalAlignment.Center);
            t.RenderTransform = new TranslateTransform(x * 72, 0);
        }
        Children.AddRange([_arc, middle, _low, _high]);
    }

    public void Set(decimal? value, string text, string unit, PillKind kind, string status)
    {
        (_value.Text, _unit.Text, _status.Text) = (text, unit, status);
        _value.With(TextBlock.ForegroundProperty, value is null ? Ui.Muted : Ui.Text);
        _status.With(TextBlock.ForegroundProperty, Ui.TextColor(kind));
        var full = Dial.FullScale(value ?? 0);
        _low.IsVisible = _high.IsVisible = value is not null;
        _high.Text = full.ToString("0.##", CultureInfo.CurrentCulture);
        _arc.With(GaugeArc.FillProperty, kind == PillKind.Warn ? Ui.WarnDot : Ui.Accent);
        _arc.Fraction = value is > 0 and { } v ? (double)Math.Min(1m, v / full) : 0;
        AutomationProperties.SetName(this, $"Weight {text} {unit}, {status}");
    }

    private sealed class GaugeArc : Control
    {
        public static readonly StyledProperty<double> FractionProperty = AvaloniaProperty.Register<GaugeArc, double>(nameof(Fraction));
        public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<GaugeArc, IBrush?>("Fill");
        public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<GaugeArc, IBrush?>("Track");

        static GaugeArc() => AffectsRender<GaugeArc>(FractionProperty, FillProperty, TrackProperty);

        public GaugeArc()
        {
            this.With(TrackProperty, Ui.Track).With(FillProperty, Ui.Accent);
            if (Ui.Animate) Transitions = [new DoubleTransition { Property = FractionProperty, Duration = TimeSpan.FromMilliseconds(380), Easing = new CubicEaseOut() }, .. Ui.Fade(FillProperty, 200)!];
        }

        public double Fraction { get => GetValue(FractionProperty); set => SetValue(FractionProperty, value); }

        public override void Render(DrawingContext g)
        {
            var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
            var r = Bounds.Width / 2 - 8;
            Arc(g, c, r, 1, GetValue(TrackProperty));
            if (Fraction > 0.002) Arc(g, c, r, Fraction, GetValue(FillProperty));
        }

        private static void Arc(DrawingContext g, Point c, double r, double fraction, IBrush? brush)
        {
            Point At(double f) { var a = (135 + 270 * f) * Math.PI / 180; return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)); }
            var geometry = new StreamGeometry();
            using (var s = geometry.Open())
            {
                s.BeginFigure(At(0), false);
                s.ArcTo(At(fraction), new Size(r, r), 0, fraction * 270 > 180, SweepDirection.Clockwise);
                s.EndFigure(false);
            }
            g.DrawGeometry(null, new Pen(brush, 13, lineCap: PenLineCap.Round), geometry);
        }
    }
}
