using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using FreightDesk.Manager.Mac.Native;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>Colours for light and dark mode, and the small building blocks of the window.</summary>
internal static class Ui
{
    // Names of the colours below. A control bound to one follows light and dark mode by itself.
    public const string Window = "FdWindow", Sidebar = "FdSidebar", SidebarSolid = "FdSidebarSolid", Card = "FdCard", Line = "FdLine", Hover = "FdHover", Stripe = "FdStripe",
        Text = "FdText", Muted = "FdMuted", Track = "FdTrack", Good = "FdGood", Warn = "FdWarn", Bad = "FdBad", GoodDot = "FdGoodDot", WarnDot = "FdWarnDot", BadDot = "FdBadDot",
        Accent = "FdAccent", Selection = "FdSelection", SelectionText = "FdSelectionText";

    /// <summary>Off for pictures and when the Mac is set to reduce motion.</summary>
    public static bool Animate { get; set; } = true;

    public static ResourceDictionary Colors()
    {
        static ResourceDictionary Palette(params (string Name, string Color)[] colors)
        {
            var d = new ResourceDictionary();
            foreach (var (name, color) in colors) d[name] = new SolidColorBrush(Color.Parse(color));
            return d;
        }
        return new ResourceDictionary
        {
            ThemeDictionaries =
            {
                [ThemeVariant.Light] = Palette((Window, "#F5F5F7"), (Sidebar, "#99F2F2F5"), (SidebarSolid, "#E9E9EC"), (Card, "#FFFFFF"), (Line, "#17000000"), (Hover, "#0D000000"), (Stripe, "#08000000"),
                    (Text, "#D9000000"), (Muted, "#6A6A70"), (Track, "#E6E6EA"), (Good, "#1D7F36"), (Warn, "#A85400"), (Bad, "#D70015"), (GoodDot, "#28C840"), (WarnDot, "#FF9500"), (BadDot, "#FF3B30")),
                [ThemeVariant.Dark] = Palette((Window, "#1E1E20"), (Sidebar, "#66262629"), (SidebarSolid, "#2A2A2D"), (Card, "#2B2B2E"), (Line, "#1FFFFFFF"), (Hover, "#14FFFFFF"), (Stripe, "#0AFFFFFF"),
                    (Text, "#E6FFFFFF"), (Muted, "#A1A1A8"), (Track, "#3C3C40"), (Good, "#32D158"), (Warn, "#FFB340"), (Bad, "#FF6961"), (GoodDot, "#30D158"), (WarnDot, "#FF9F0A"), (BadDot, "#FF453A")),
            },
        };
    }

    public static T With<T>(this T control, AvaloniaProperty property, string color) where T : AvaloniaObject
    {
        control[!property] = new DynamicResourceExtension(color);
        return control;
    }

    public static string TextColor(PillKind k) => k switch { PillKind.Good => Good, PillKind.Warn => Warn, PillKind.Bad => Bad, _ => Muted };
    public static string DotColor(PillKind k) => k switch { PillKind.Good => GoodDot, PillKind.Warn => WarnDot, PillKind.Bad => BadDot, _ => Muted };

    // ------------------------------------------------------------------ text and pictures

    public static TextBlock Label(string? text, double size = 13, FontWeight weight = FontWeight.Normal, string? color = Text)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        return color is null ? t : t.With(TextBlock.ForegroundProperty, color);
    }

    public static TextBlock OneLine(this TextBlock t)
    {
        (t.TextWrapping, t.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        return t;
    }

    /// <summary>Digits of equal width, so changing numbers do not jitter.</summary>
    public static TextBlock Digits(this TextBlock t)
    {
        t.FontFeatures = FontFeatureCollection.Parse("tnum");
        return t;
    }

    public const string Gauge = "M2.5,14 A7.5,7.5 0 1 1 17.5,14 M10,13 L13.5,8 M10,13 h0.01", Printer = "M6,7 V3 H14 V7 M6,14 H3.5 V7 H16.5 V14 H14 M6,11.5 H14 V17 H6 Z",
        Scale = "M3,17 H17 M4.5,17 L6,9 H14 L15.5,17 M4,5 H16 M10,5 V9", Lines = "M4,5 H16 M4,10 H16 M4,15 H11", Info = "M10,9 V15 M10,5.5 V5.6",
        Refresh = "M16.5,10 A6.5,6.5 0 1 1 14.4,5.2 M14.8,2 V5.6 H11.2", More = "M4,10 A0.4,0.4 0 1 1 4,10.01 Z M10,10 A0.4,0.4 0 1 1 10,10.01 Z M16,10 A0.4,0.4 0 1 1 16,10.01 Z", Chevron = "M7.5,4.5 L13,10 L7.5,15.5", Check = "M4,10.5 L8.2,14.8 L16,5.5",
        Cable = "M7,2.5 V7 M13,2.5 V7 M4.5,7 H15.5 V10 A5.5,5.5 0 0 1 4.5,10 Z M10,15.5 V18";

    /// <summary>A line icon on a 20 x 20 grid.</summary>
    public static Control Icon(string data, double size = 16, string color = Text, double weight = 1.5)
    {
        var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data), StrokeThickness = weight, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Width = 20, Height = 20, Stretch = Stretch.None };
        path.With(Shape.StrokeProperty, color);
        return new Viewbox { Width = size, Height = size, Child = path, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>White icon on a coloured rounded square, as in System Settings.</summary>
    public static Border Tile(string data, string color, double size = 20)
    {
        var c = Color.Parse(color);
        var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data), Stroke = Brushes.White, StrokeThickness = 1.9, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Width = 20, Height = 20, Stretch = Stretch.None };
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.26), VerticalAlignment = VerticalAlignment.Center,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Lighter(c), 0), new GradientStop(c, 1) },
            },
            Child = new Viewbox { Width = size * 0.68, Height = size * 0.68, Child = path },
        };
    }

    private static Color Lighter(Color c) => Color.FromRgb((byte)(c.R + (255 - c.R) / 5), (byte)(c.G + (255 - c.G) / 5), (byte)(c.B + (255 - c.B) / 5));

    public static Bitmap Picture(string name)
    {
        using var s = typeof(Ui).Assembly.GetManifestResourceStream(name)!;
        return new Bitmap(s);
    }

    public static Image Logo(double size)
    {
        var image = new Image { Source = Picture("icon.png"), Width = size, Height = size };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return image;
    }

    public static Ellipse Dot(double size = 8) => new() { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };

    // ------------------------------------------------------------------ buttons

    public static Button Button(string text, Action click, bool accent = false)
    {
        var b = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center };
        if (accent) b.Classes.Add("accent");
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Flat icon button for the title bar.</summary>
    public static Button IconButton(string icon, string name, Action? click = null)
    {
        var b = new Button { Content = Icon(icon, 17, Muted), Theme = Flat(6), Width = 32, Height = 28, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(b, name);
        ToolTip.SetTip(b, name);
        if (click is not null) b.Click += (_, _) => click();
        return b;
    }

    public static Button Link(string text, Action click)
    {
        var b = new Button { Content = Label(text, 13, FontWeight.Normal, Accent), Theme = Flat(4), Padding = new Thickness(4, 2), Margin = new Thickness(0, 0, -4, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand) };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A button without a frame that lights up under the pointer.</summary>
    public static ControlTheme Flat(double radius, string? background = null)
    {
        var theme = new ControlTheme(typeof(Button))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, background is null ? Brushes.Transparent : new DynamicResourceExtension(background)),
                new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<Button>((b, _) => new Border
                {
                    CornerRadius = new CornerRadius(radius), Transitions = Fade(Border.BackgroundProperty),
                    [!Border.BackgroundProperty] = b[!TemplatedControl.BackgroundProperty],
                    [!Border.BorderBrushProperty] = b[!TemplatedControl.BorderBrushProperty],
                    [!Border.BorderThicknessProperty] = b[!TemplatedControl.BorderThicknessProperty],
                    Child = new ContentPresenter
                    {
                        Name = "PART_ContentPresenter", [!ContentPresenter.ContentProperty] = b[!ContentControl.ContentProperty], [!Layoutable.MarginProperty] = b[!TemplatedControl.PaddingProperty],
                        [!ContentPresenter.HorizontalContentAlignmentProperty] = b[!ContentControl.HorizontalContentAlignmentProperty], VerticalContentAlignment = VerticalAlignment.Center,
                    },
                })),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
            },
        };
        theme.Children.Add(new Style(x => x.Nesting().Class(":pointerover")) { Setters = { new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension(Hover)) } });
        theme.Children.Add(new Style(x => x.Nesting().Class(":pressed")) { Setters = { new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension(Line)) } });
        theme.Children.Add(new Style(x => x.Nesting().Class(":disabled")) { Setters = { new Setter(Visual.OpacityProperty, 0.4) } });
        return theme;
    }

    /// <summary>A list row: flat, coloured when selected, striped when it has the class "odd".</summary>
    public static ControlTheme ListRow(double height, double radius, Thickness margin, Thickness padding)
    {
        var theme = new ControlTheme(typeof(ListBoxItem))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.ForegroundProperty, new DynamicResourceExtension(Text)),
                new Setter(Layoutable.HeightProperty, height),
                new Setter(Layoutable.MarginProperty, margin),
                new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<ListBoxItem>((i, _) => new Border
                {
                    CornerRadius = new CornerRadius(radius), Padding = padding, [!Border.BackgroundProperty] = i[!TemplatedControl.BackgroundProperty],
                    Child = new ContentPresenter { Name = "PART_ContentPresenter", VerticalContentAlignment = VerticalAlignment.Center, [!ContentPresenter.ContentProperty] = i[!ContentControl.ContentProperty], [!ContentPresenter.ContentTemplateProperty] = i[!ContentControl.ContentTemplateProperty] },
                })),
            },
        };
        theme.Children.Add(new Style(x => x.Nesting().Class("odd")) { Setters = { new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension(Stripe)) } });
        if (radius > 0) theme.Children.Add(new Style(x => x.Nesting().Class(":pointerover")) { Setters = { new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension(Hover)) } });
        theme.Children.Add(new Style(x => x.Nesting().Class(":selected"))
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension(Selection)), new Setter(TemplatedControl.ForegroundProperty, new DynamicResourceExtension(SelectionText)) },
        });
        return theme;
    }

    // ------------------------------------------------------------------ layout

    public static StackPanel Row(double spacing, params Control[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
        p.Children.AddRange(items);
        return p;
    }

    public static StackPanel Column(double spacing, params Control[] items)
    {
        var p = new StackPanel { Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
        p.Children.AddRange(items);
        return p;
    }

    /// <summary>One line of a group: something on the left, something on the right.</summary>
    public static Border Line2(Control left, Control? right = null, double height = 42)
    {
        var d = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        if (right is not null)
        {
            right.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(right, Dock.Right);
            d.Children.Add(right);
        }
        d.Children.Add(left);
        return new Border { MinHeight = height, Padding = new Thickness(14, 8), Child = d };
    }

    public static Border Surface(Control content) => new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), ClipToBounds = true, Child = content }
        .With(Border.BackgroundProperty, Card).With(Border.BorderBrushProperty, Line);

    /// <summary>A rounded group with thin lines between its rows, as in System Settings.</summary>
    public static Border Group(params Control[] rows)
    {
        var p = new StackPanel();
        Fill(p, rows);
        return Surface(p);
    }

    public static void Fill(StackPanel group, IEnumerable<Control> rows)
    {
        group.Children.Clear();
        foreach (var row in rows)
        {
            if (group.Children.Count > 0) group.Children.Add(new Border { Height = 1, Margin = new Thickness(14, 0, 0, 0) }.With(Border.BackgroundProperty, Line));
            group.Children.Add(row);
        }
    }

    public static TextBlock Heading(string text)
    {
        var t = Label(text, 13, FontWeight.SemiBold);
        t.Margin = new Thickness(2, 6, 0, -4);
        return t;
    }

    /// <summary>What a page shows when there is nothing to list.</summary>
    public static StackPanel Empty(string icon, string color, string heading, string text, Control? action = null)
    {
        var line = Label(text, 13, FontWeight.Normal, Muted);
        (line.TextAlignment, line.MaxWidth) = (TextAlignment.Center, 380);
        var p = Column(8, Tile(icon, color, 60), Label(heading, 17, FontWeight.SemiBold), line);
        (p.Margin, p.VerticalAlignment) = (new Thickness(24, 0, 24, 60), VerticalAlignment.Center);
        if (action is not null)
        {
            action.Margin = new Thickness(0, 8, 0, 0);
            p.Children.Add(action);
        }
        foreach (var c in p.Children) c.HorizontalAlignment = HorizontalAlignment.Center;
        return p;
    }

    /// <summary>A scrolling page body with a comfortable line length in wide windows.</summary>
    public static ScrollViewer Scroll(params Control[] items) => new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Content = Body(items),
    };

    private static StackPanel Body(Control[] items)
    {
        var p = new StackPanel { Spacing = 14, Margin = new Thickness(24, 6, 24, 24), MaxWidth = 760 };
        p.Children.AddRange(items);
        return p;
    }

    // ------------------------------------------------------------------ motion

    public static Transitions? Fade(AvaloniaProperty brush, int milliseconds = 120) =>
        Animate ? [new BrushTransition { Property = brush, Duration = TimeSpan.FromMilliseconds(milliseconds) }] : null;

    /// <summary>Fades a page in while it rises a little.</summary>
    public static void Appear(Control c)
    {
        if (!Animate) return;
        var a = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(190), Easing = new CubicEaseOut(),
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Visual.OpacityProperty, 0d), new Setter(TranslateTransform.YProperty, 7d) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.OpacityProperty, 1d), new Setter(TranslateTransform.YProperty, 0d) } },
            },
        };
        _ = a.RunAsync(c);
    }
}

/// <summary>A message with one or two buttons: the Mac's own alert, or a plain window when alerts are not ready and on a developer PC.</summary>
internal static class Dialog
{
    /// <summary>Returns true for the first button.</summary>
    public static async Task<bool> ShowAsync(Window? owner, string heading, string text, string ok = "OK", string? cancel = null, bool warning = false)
    {
        if (Desktop.AlertsReady) return Desktop.Alert(heading, text, warning, cancel is null ? [ok] : [ok, cancel]) == 0;
        if (OperatingSystem.IsMacOS()) TrayLog.Info("macOS's icon service has not answered yet; showing a plain message");

        var done = new TaskCompletionSource<bool>();
        var w = new Window { Title = AppInfo.ProductName, Width = 420, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var buttons = Ui.Row(8, Ui.Button(ok, () => { done.TrySetResult(true); w.Close(); }, accent: true));
        if (cancel is not null) buttons.Children.Insert(0, Ui.Button(cancel, w.Close));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        w.Content = new StackPanel { Margin = new Thickness(24), Spacing = 14, Children = { Ui.Label(heading, 15, FontWeight.SemiBold), Ui.Label(text), buttons } };
        w.Closed += (_, _) => done.TrySetResult(false);
        if (owner is { IsVisible: true }) _ = w.ShowDialog(owner);
        else w.Show();
        return await done.Task;
    }
}
