using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>Colours and small building blocks; same look as the Windows window.</summary>
internal static class Ui
{
    public static readonly IBrush Window = Brush.Parse("#F3F3F3"), Card = Brushes.White, Border = Brush.Parse("#E5E5E5"), Text = Brush.Parse("#1B1B1B"),
        Muted = Brush.Parse("#606060"), NavSelected = Brush.Parse("#E1E1E1"), Track = Brush.Parse("#ECECEC"), Accent = Brush.Parse("#005FB8"), AccentSoft = Brush.Parse("#E0EBF6");

    public static IBrush Front(PillKind k) => Brush.Parse(k switch { PillKind.Good => "#0F7B0F", PillKind.Warn => "#9D5D00", PillKind.Bad => "#C42B1C", _ => "#606060" });
    public static IBrush Back(PillKind k) => Brush.Parse(k switch { PillKind.Good => "#DFF6DD", PillKind.Warn => "#FFF4CE", PillKind.Bad => "#FDE7E9", _ => "#ECECEC" });

    public static TextBlock Label(string text, double size = 13, bool bold = false, IBrush? color = null) => new()
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, Foreground = color ?? Text,
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
    };

    public static Button Button(string text, Action click, bool accent = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(14, 6), CornerRadius = new CornerRadius(5) };
        if (accent) b.Classes.Add("accent");
        b.Click += (_, _) => click();
        return b;
    }

    public static StackPanel Row(params Control[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        p.Children.AddRange(items);
        return p;
    }

    public static Border CardOf(Control content, double padding = 16) => new()
    {
        Background = Card, BorderBrush = Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(padding), Child = content,
    };

    public static Avalonia.Controls.Shapes.Path Icon(string data, IBrush? color = null, double size = 18) => new()
    {
        Data = Geometry.Parse(data), Stroke = color ?? Text, StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
        Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
    };

    public const string Home = "M2,9 L10,2 L18,9 M4,8 V18 H8 V12 H12 V18 H16 V8", Printer = "M5,7 V2 H15 V7 M5,14 H2 V7 H18 V14 H15 M5,11 H15 V18 H5 Z",
        Scale = "M2,18 H18 M4,18 L5,8 H15 L16,18 M3,4 H17 M10,4 V8 M10,14 L12,11", Lines = "M3,4 H17 M3,8 H17 M3,12 H17 M3,16 H11", Info = "M10,2 A8,8 0 1 1 9.99,2 M10,9 V14 M10,6 V6.2";
}

/// <summary>Rounded status label.</summary>
internal sealed class Pill : Border
{
    private readonly Ellipse _dot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _text = Ui.Label("", 13, true);

    public Pill()
    {
        CornerRadius = new CornerRadius(13);
        Padding = new Thickness(11, 4, 13, 4);
        HorizontalAlignment = HorizontalAlignment.Right;
        Child = Ui.Row(_dot, _text);
    }

    public void Set(PillKind kind, string text)
    {
        Background = Ui.Back(kind);
        _dot.Fill = _text.Foreground = Ui.Front(kind);
        _text.Text = text;
    }
}

/// <summary>Overview tile: icon, title and one coloured value.</summary>
internal sealed class Tile : Border
{
    private readonly TextBlock _value = Ui.Label("…", 21, true);

    public Tile(string icon, string title)
    {
        var (background, border) = (Ui.Card, Ui.Border);
        Background = background;
        BorderBrush = border;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(18);
        Height = 126;
        Child = new StackPanel { Spacing = 12, Children = { Ui.Row(Ui.Icon(icon, Ui.Accent), Ui.Label(title, 13, false, Ui.Muted)), _value } };
        _value.TextWrapping = TextWrapping.NoWrap;
        _value.TextTrimming = TextTrimming.CharacterEllipsis;
    }

    public void Set(PillKind kind, string value)
    {
        _value.Text = value;
        _value.Foreground = kind == PillKind.Neutral ? Ui.Muted : Ui.Front(kind);
    }
}

/// <summary>270-degree dial with the weight in the middle.</summary>
internal sealed class WeightDial : Control
{
    private decimal? _value;
    private string _text = "--", _unit = "", _status = "No data";
    private PillKind _kind;

    public void Set(decimal? value, string text, string unit, PillKind kind, string status)
    {
        (_value, _text, _unit, _kind, _status) = (value, text, unit, kind, status);
        Avalonia.Automation.AutomationProperties.SetName(this, $"Weight {text} {unit}, {status}");
        InvalidateVisual();
    }

    public override void Render(DrawingContext g)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height + 30) - 24;
        var c = new Point(Bounds.Width / 2, 12 + size / 2);
        Arc(g, c, size / 2, 1, Ui.Track);
        if (_value is > 0 and { } v)
        {
            var full = Dial.FullScale(v);
            Arc(g, c, size / 2, Math.Max(0.01, (double)Math.Min(1m, v / full)), _kind == PillKind.Good ? Ui.Accent : Ui.Front(_kind));
            Draw(g, "0", 11, false, Ui.Muted, new Point(c.X - size / 2 * 0.62, c.Y + size / 2 * 0.86));
            Draw(g, full.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture), 11, false, Ui.Muted, new Point(c.X + size / 2 * 0.62, c.Y + size / 2 * 0.86));
        }
        Draw(g, _text, 44, true, Ui.Text, new Point(c.X, c.Y - 12));
        Draw(g, _unit, 16, false, Ui.Muted, new Point(c.X, c.Y + 26));
        Draw(g, _status, 13, true, Ui.Front(_kind), new Point(c.X, c.Y + 56));
    }

    private static void Arc(DrawingContext g, Point c, double r, double fraction, IBrush brush)
    {
        Point At(double f) { var a = (135 + 270 * f) * Math.PI / 180; return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)); }
        var geometry = new StreamGeometry();
        using (var s = geometry.Open())
        {
            s.BeginFigure(At(0), false);
            s.ArcTo(At(fraction), new Size(r, r), 0, fraction * 270 > 180, SweepDirection.Clockwise);
            s.EndFigure(false);
        }
        g.DrawGeometry(null, new Pen(brush, 16, lineCap: PenLineCap.Round), geometry);
    }

    private static void Draw(DrawingContext g, string text, double size, bool bold, IBrush brush, Point center)
    {
        var t = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, bold ? FontWeight.SemiBold : FontWeight.Normal), size, brush);
        g.DrawText(t, new Point(center.X - t.Width / 2, center.Y - t.Height / 2));
    }
}

/// <summary>A small message window with one or two buttons. Returns true for the first button.</summary>
internal static class Dialog
{
    public static async Task<bool> ShowAsync(Window? owner, string heading, string text, string ok = "OK", string? cancel = null)
    {
        var done = new TaskCompletionSource<bool>();
        var w = new Window
        {
            Title = AppInfo.ProductName, Width = 440, SizeToContent = SizeToContent.Height, CanResize = false, Background = Ui.Window, RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light,
            WindowStartupLocation = owner is { IsVisible: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        var yes = Ui.Button(ok, () => { done.TrySetResult(true); w.Close(); }, accent: true);
        yes.IsDefault = true;
        var buttons = Ui.Row(yes);
        if (cancel is not null) buttons.Children.Insert(0, Ui.Button(cancel, w.Close));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        w.Content = new StackPanel { Margin = new Thickness(24), Spacing = 14, Children = { Ui.Label(heading, 16, true), Ui.Label(text), buttons } };
        w.Closed += (_, _) => done.TrySetResult(false);
        if (owner is { IsVisible: true }) _ = w.ShowDialog(owner);
        else w.Show();
        w.Activate();
        return await done.Task;
    }
}
