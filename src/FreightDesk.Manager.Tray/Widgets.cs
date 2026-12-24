using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;

namespace FreightDesk.Manager.Tray;

/// <summary>Icon font (Segoe Fluent Icons on Windows 11, Segoe MDL2 Assets on Windows 10).</summary>
internal static class Glyphs
{
    public const string Service = "\uE770", Globe = "\uE774", Scale = "\uE9D9", Printer = "\uE749";
    private static readonly string Family = PickFamily();

    public static Font Font(float size) => new(Family, size);

    private static string PickFamily()
    {
        using var fonts = new System.Drawing.Text.InstalledFontCollection();
        return fonts.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
    }

    public static Color For(PillKind kind) => kind switch
    {
        PillKind.Good => Theme.Good, PillKind.Warn => Theme.Warn, PillKind.Bad => Theme.Bad, _ => Theme.Muted,
    };
}

/// <summary>Overview tile: icon, small caption, coloured dot and one big word or number. Details go in the tooltip.</summary>
internal sealed class Tile : Control
{
    private readonly string _glyph;
    private PillKind _kind;
    private string _value = "…";

    public Tile(string glyph, string caption)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _glyph = glyph;
        Text = caption;
        AccessibleName = caption;
        Height = 132;
        Margin = new Padding(0, 0, 12, 12);
        Dock = DockStyle.Fill;
    }

    public void Set(PillKind kind, string value)
    {
        if (kind == _kind && value == _value) return;
        _kind = kind;
        _value = value;
        AccessibleDescription = value;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Window);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Theme.Rounded(r, 8))
        using (var fill = new SolidBrush(Theme.Card))
        using (var pen = new Pen(Theme.Border))
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
        // Icon in a soft accent circle.
        using (var soft = new SolidBrush(Color.FromArgb(28, Theme.Accent)))
            g.FillEllipse(soft, 16, 16, 36, 36);
        using (var icon = Glyphs.Font(14f))
            TextRenderer.DrawText(g, _glyph, icon, new Rectangle(16, 16, 36, 36), Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, Text, Theme.Body, new Rectangle(62, 16, Width - 70, 36), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

        var color = Glyphs.For(_kind);
        using (var dot = new SolidBrush(color))
            g.FillEllipse(dot, 18, Height - 46, 12, 12);
        TextRenderer.DrawText(g, _value, Theme.Big, new Rectangle(38, Height - 66, Width - 44, 52), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }
}

/// <summary>One printer: icon, name, Default badge and a small Test button.</summary>
internal sealed class PrinterCard : Panel
{
    private readonly bool _isDefault;
    private readonly bool _supported;

    public PrinterCard(string name, bool isDefault, bool supported, Action<string> test)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Text = name;
        _isDefault = isDefault;
        _supported = supported;
        Height = 68; // 60 card + 8 gap
        Dock = DockStyle.Top;
        var button = new Button
        {
            Text = "Test", AutoSize = false, Size = new Size(64, 30), FlatStyle = FlatStyle.Flat, BackColor = Theme.Card,
            ForeColor = Theme.Text, Cursor = Cursors.Hand, Anchor = AnchorStyles.Top | AnchorStyles.Right, Enabled = supported,
        };
        button.FlatAppearance.BorderColor = Theme.Border;
        button.Location = new Point(Width - button.Width - 16, 15);
        button.Click += (_, _) => test(name);
        Controls.Add(button);
        Resize += (_, _) => button.Left = Width - button.Width - 16;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Window);
        using (var path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 9), 8))
        using (var fill = new SolidBrush(Theme.Card))
        using (var pen = new Pen(Theme.Border))
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
        using (var icon = Glyphs.Font(16f))
            TextRenderer.DrawText(g, Glyphs.Printer, icon, new Rectangle(14, 0, 32, Height - 8), _supported ? Theme.Accent : Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        var nameSize = TextRenderer.MeasureText(g, Text, Theme.BodyBold);
        var maxName = Width - 56 - 100 - (_isDefault ? 80 : 0);
        var nameRect = new Rectangle(56, 0, Math.Min(nameSize.Width + 4, Math.Max(40, maxName)), Height - 8);
        TextRenderer.DrawText(g, Text, Theme.BodyBold, nameRect, _supported ? Theme.Text : Theme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        if (_isDefault)
        {
            var badge = new Rectangle(nameRect.Right + 8, (Height - 8) / 2 - 11, 66, 22);
            using var path = Theme.Rounded(badge, 10);
            using var b = new SolidBrush(Color.FromArgb(30, Theme.Accent));
            g.FillPath(b, path);
            TextRenderer.DrawText(g, "Default", Theme.Small, badge, Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}

/// <summary>
/// Dial-style weight display: a 270° arc filled to the weight against an automatic full scale, the weight in the
/// middle, the unit under it and a coloured stable / in-motion indicator.
/// </summary>
internal sealed class WeightDial : Control
{
    private decimal? _value;
    private string _text = "--";
    private string _unit = "";
    private string _status = "No data";
    private PillKind _kind;

    public WeightDial()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Size = new Size(300, 268);
        AccessibleRole = AccessibleRole.Indicator;
        AccessibleName = "Weight";
    }

    public void Set(decimal? value, string text, string unit, PillKind kind, string status)
    {
        _value = value;
        _text = text;
        _unit = unit;
        _kind = kind;
        _status = status;
        AccessibleDescription = $"{text} {unit} {status}";
        Invalidate();
    }

    internal static decimal FullScale(decimal v) => Dial.FullScale(v);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        var size = Math.Min(Width, Height + 30) - 24;
        var rect = new Rectangle((Width - size) / 2, 12, size, size);
        const float start = 135f, sweep = 270f;
        using (var track = new Pen(Theme.NeutralBg, 16) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(track, rect, start, sweep);
        if (_value is { } v && v > 0)
        {
            var frac = (float)Math.Min(1m, v / FullScale(v));
            var color = _kind == PillKind.Good ? Theme.Accent : Glyphs.For(_kind);
            using var arc = new Pen(color, 16) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arc, rect, start, Math.Max(2f, sweep * frac));
            var full = FullScale(v).ToString("0.##", CultureInfo.CurrentCulture);
            TextRenderer.DrawText(g, "0", Theme.Small, new Rectangle(rect.Left + 8, rect.Bottom - 46, 40, 20), Theme.Muted, TextFormatFlags.Left);
            TextRenderer.DrawText(g, full, Theme.Small, new Rectangle(rect.Right - 68, rect.Bottom - 46, 60, 20), Theme.Muted, TextFormatFlags.Right);
        }
        var cy = rect.Top + rect.Height / 2;
        TextRenderer.DrawText(g, _text, Theme.Huge, new Rectangle(0, cy - 66, Width, 70), Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, _unit, Theme.Subtitle, new Rectangle(0, cy + 6, Width, 26), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        var color2 = Glyphs.For(_kind);
        var statusSize = TextRenderer.MeasureText(g, _status, Theme.BodyBold);
        var w = statusSize.Width + 34;
        var pill = new Rectangle((Width - w) / 2, cy + 42, w, 26);
        using (var path = Theme.Rounded(pill, 12))
        using (var bg = new SolidBrush(_kind switch { PillKind.Good => Theme.GoodBg, PillKind.Warn => Theme.WarnBg, PillKind.Bad => Theme.BadBg, _ => Theme.NeutralBg }))
            g.FillPath(bg, path);
        using (var dot = new SolidBrush(color2))
            g.FillEllipse(dot, pill.Left + 11, pill.Top + 9, 8, 8);
        TextRenderer.DrawText(g, _status, Theme.BodyBold, new Rectangle(pill.Left + 24, pill.Top, pill.Width - 26, pill.Height), color2,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
    }
}

/// <summary>Tray icons with a green / amber / red health dot in the corner.</summary>
internal static class TrayIcons
{
    public static Icon WithDot(Icon baseIcon, Color dot)
    {
        var size = baseIcon.Width;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.DrawIcon(baseIcon, new Rectangle(0, 0, size, size));
            var d = Math.Max(6, size * 9 / 16);
            var r = new Rectangle(size - d, size - d, d - 1, d - 1);
            using var ring = new SolidBrush(Color.White);
            g.FillEllipse(ring, r);
            using var fill = new SolidBrush(dot);
            var inner = Rectangle.Inflate(r, -Math.Max(1, size / 16), -Math.Max(1, size / 16));
            g.FillEllipse(fill, inner);
        }
        var h = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(h);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(h);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);
}
