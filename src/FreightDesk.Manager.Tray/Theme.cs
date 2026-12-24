using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FreightDesk.Manager.Tray;

/// <summary>Light theme following the Windows accent colour; Segoe UI Variable when available.</summary>
internal static class Theme
{
    public static readonly Color Window = Color.FromArgb(243, 243, 243);
    public static readonly Color Card = Color.White;
    public static readonly Color Border = Color.FromArgb(229, 229, 229);
    public static readonly Color Text = Color.FromArgb(27, 27, 27);
    public static readonly Color Muted = Color.FromArgb(96, 96, 96);
    public static readonly Color NavHover = Color.FromArgb(233, 233, 233);
    public static readonly Color NavSelected = Color.FromArgb(225, 225, 225);
    public static readonly Color Good = Color.FromArgb(15, 123, 15);
    public static readonly Color GoodBg = Color.FromArgb(223, 246, 221);
    public static readonly Color Warn = Color.FromArgb(157, 93, 0);
    public static readonly Color WarnBg = Color.FromArgb(255, 244, 206);
    public static readonly Color Bad = Color.FromArgb(196, 43, 28);
    public static readonly Color BadBg = Color.FromArgb(253, 231, 233);
    public static readonly Color NeutralBg = Color.FromArgb(236, 236, 236);

    public static Color Accent { get; } = ReadAccent();

    private static readonly string Family = PickFamily();

    public static Font Body { get; } = new(Family, 9.75f);
    public static Font BodyBold { get; } = new(Family, 9.75f, FontStyle.Bold);
    public static Font Small { get; } = new(Family, 8.75f);
    public static Font Title { get; } = new(Family.Replace(" Text", " Display", StringComparison.Ordinal), 15f, FontStyle.Bold);
    public static Font Subtitle { get; } = new(Family, 12f, FontStyle.Bold);
    public static Font Big { get; } = new(Family.Replace(" Text", " Display", StringComparison.Ordinal), 22f, FontStyle.Bold);
    public static Font Huge { get; } = new(Family.Replace(" Text", " Display", StringComparison.Ordinal), 40f, FontStyle.Bold);

    private static string PickFamily()
    {
        using var fonts = new System.Drawing.Text.InstalledFontCollection();
        return fonts.Families.Any(f => f.Name == "Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    }

    private static Color ReadAccent()
    {
        try
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int abgr)
            {
                var c = Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
                // Keep contrast on white: darken very light accents.
                return c.GetBrightness() > 0.6f ? ControlPaint.Dark(c, 0.3f) : c;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException) { }
        return Color.FromArgb(0, 95, 184);
    }

    public static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>Rounded window corners and Mica-free light caption on Windows 11 (ignored elsewhere).</summary>
    public static void ApplyWindowChrome(IntPtr hwnd)
    {
        try
        {
            var round = 2; // DWMWCP_ROUND
            _ = DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

/// <summary>Rounded status pill (green / amber / red / grey).</summary>
internal sealed class Pill : Control
{
    private PillKind _kind;

    public Pill()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Font = Theme.Small;
        Margin = new Padding(0, 2, 0, 2);
        Height = 24;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public PillKind Kind
    {
        get => _kind;
        set { _kind = value; Invalidate(); }
    }

    public void Set(PillKind kind, string text)
    {
        _kind = kind;
        Text = text;
        using var g = CreateGraphics();
        Width = (int)Math.Ceiling(g.MeasureString(text, Theme.BodyBold).Width) + 34;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var (fg, bg) = _kind switch
        {
            PillKind.Good => (Theme.Good, Theme.GoodBg),
            PillKind.Warn => (Theme.Warn, Theme.WarnBg),
            PillKind.Bad => (Theme.Bad, Theme.BadBg),
            _ => (Theme.Muted, Theme.NeutralBg),
        };
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Theme.Rounded(r, Height / 2 - 1))
        using (var b = new SolidBrush(bg))
            e.Graphics.FillPath(b, path);
        using (var dot = new SolidBrush(fg))
            e.Graphics.FillEllipse(dot, 10, Height / 2 - 4, 8, 8);
        TextRenderer.DrawText(e.Graphics, Text, Theme.BodyBold, new Rectangle(24, 0, Width - 28, Height), fg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
    }
}

/// <summary>White card with a soft border and rounded corners. It is itself a one-column table: add rows with <see cref="Add"/>.</summary>
internal sealed class Card : TableLayoutPanel
{
    public Card(string? title = null)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
        ColumnCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Padding = new Padding(18, 14, 18, 16);
        Margin = new Padding(0, 0, 0, 12);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Fill;
        if (title is not null)
            Add(new Label { Text = title, Font = Theme.Subtitle, ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 0, 0, 8) });
    }

    public Card Add(Control c)
    {
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(c, 0, Controls.Count);
        return this;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Window);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.Rounded(r, 8);
        using var fill = new SolidBrush(Theme.Card);
        using var pen = new Pen(Theme.Border);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
    }
}
/// <summary>Left navigation item with an accent bar when selected.</summary>
internal sealed class NavItem : Control
{
    private bool _hover;
    private bool _selected;

    public NavItem(string glyph, string text)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        Glyph = glyph;
        Text = text;
        Height = 40;
        Dock = DockStyle.Top;
        Cursor = Cursors.Hand;
        Font = Theme.Body;
        TabStop = true;
        AccessibleRole = AccessibleRole.PageTab;
        AccessibleName = text;
    }

    public string Glyph { get; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => _selected;
        set { _selected = value; Invalidate(); }
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space) OnClick(EventArgs.Empty);
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Window);
        var r = new Rectangle(6, 3, Width - 12, Height - 6);
        if (_selected || _hover)
        {
            using var path = Theme.Rounded(r, 5);
            using var b = new SolidBrush(_selected ? Theme.NavSelected : Theme.NavHover);
            e.Graphics.FillPath(b, path);
        }
        if (_selected)
        {
            using var accent = new SolidBrush(Theme.Accent);
            using var bar = Theme.Rounded(new Rectangle(6, Height / 2 - 8, 3, 16), 1);
            e.Graphics.FillPath(accent, bar);
        }
        if (Focused) ControlPaint.DrawFocusRectangle(e.Graphics, r);
        using var glyphFont = new Font("Segoe Fluent Icons", 11f);
        var gf = glyphFont.Name == "Segoe Fluent Icons" ? glyphFont : new Font("Segoe MDL2 Assets", 11f);
        TextRenderer.DrawText(e.Graphics, Glyph, gf, new Rectangle(18, 0, 24, Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        if (!ReferenceEquals(gf, glyphFont)) gf.Dispose();
        TextRenderer.DrawText(e.Graphics, Text, _selected ? Theme.BodyBold : Theme.Body, new Rectangle(50, 0, Width - 56, Height), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }
}

