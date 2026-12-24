using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

// Draws the FreightDesk tray/app icon: the FDO favicon artwork (white bold "FDO" on an orange disc)
// at 16, 32, 48 and 256 px and writes a Windows .ico. Small sizes are 32-bpp DIBs (what the shell and
// NotifyIcon handle best), 256 px is PNG-compressed (Vista+ format).
var output = args.Length > 0 ? args[0] : Path.Combine("src", "FreightDesk.Manager.Tray", "Assets", "freightdesk.ico");
int[] sizes = [16, 32, 48, 256];

var frames = sizes.Select(s => (Size: s, Data: s >= 256 ? Png(Render(s)) : Dib(Render(s)))).ToList();

Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
using (var fs = File.Create(output))
using (var w = new BinaryWriter(fs))
{
    w.Write((ushort)0);            // reserved
    w.Write((ushort)1);            // type: icon
    w.Write((ushort)frames.Count);
    var offset = 6 + 16 * frames.Count;
    foreach (var (size, data) in frames)
    {
        w.Write((byte)(size >= 256 ? 0 : size)); // 0 means 256
        w.Write((byte)(size >= 256 ? 0 : size));
        w.Write((byte)0);          // palette
        w.Write((byte)0);          // reserved
        w.Write((ushort)1);        // planes
        w.Write((ushort)32);       // bpp
        w.Write(data.Length);
        w.Write(offset);
        offset += data.Length;
    }
    foreach (var (_, data) in frames) w.Write(data);
}
Console.WriteLine($"Wrote {Path.GetFullPath(output)} ({string.Join(", ", sizes.Select(s => $"{s}px"))})");

// Optional second argument: a folder for PNG previews of every size.
if (args.Length > 1)
{
    Directory.CreateDirectory(args[1]);
    foreach (var s in sizes) File.WriteAllBytes(Path.Combine(args[1], $"freightdesk-{s}.png"), Png(Render(s)));
}

static Bitmap Render(int size)
{
    var orange = Color.FromArgb(255, 239, 83, 35);
    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    g.TextRenderingHint = size <= 16 ? TextRenderingHint.AntiAliasGridFit : TextRenderingHint.AntiAlias;
    g.Clear(Color.Transparent);

    var inset = size <= 16 ? 0f : size / 32f;
    using (var disc = new SolidBrush(orange))
        g.FillEllipse(disc, inset, inset, size - 2 * inset - (size <= 16 ? 0.5f : 0), size - 2 * inset - (size <= 16 ? 0.5f : 0));

    // Text as a path so it scales exactly to the disc, independent of font hinting.
    using var path = new GraphicsPath();
    using var family = new FontFamily("Arial");
    path.AddString("FDO", family, (int)FontStyle.Bold, 100f, PointF.Empty, StringFormat.GenericTypographic);
    var bounds = path.GetBounds();
    var targetWidth = size * (size <= 16 ? 0.86f : 0.70f);
    var scale = targetWidth / bounds.Width;
    using var m = new Matrix();
    m.Translate(size / 2f, size / 2f);
    m.Scale(scale, scale * (size <= 16 ? 1.25f : 1.1f));
    m.Translate(-(bounds.Left + bounds.Width / 2f), -(bounds.Top + bounds.Height / 2f));
    path.Transform(m);
    g.FillPath(Brushes.White, path);
    return bmp;
}

static byte[] Png(Bitmap bmp)
{
    using (bmp)
    using (var ms = new MemoryStream())
    {
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }
}

// BITMAPINFOHEADER + bottom-up BGRA pixels + 1-bpp AND mask (all zero: alpha decides).
static byte[] Dib(Bitmap bmp)
{
    using (bmp)
    using (var ms = new MemoryStream())
    using (var w = new BinaryWriter(ms))
    {
        int n = bmp.Width;
        var maskStride = (n + 31) / 32 * 4;
        w.Write(40);              // biSize
        w.Write(n);               // biWidth
        w.Write(n * 2);           // biHeight: XOR + AND
        w.Write((ushort)1);       // planes
        w.Write((ushort)32);      // bpp
        w.Write(0);               // BI_RGB
        w.Write(n * n * 4 + maskStride * n);
        w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        for (var y = n - 1; y >= 0; y--)
        {
            for (var x = 0; x < n; x++)
            {
                var c = bmp.GetPixel(x, y);
                w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
            }
        }
        w.Write(new byte[maskStride * n]);
        w.Flush();
        return ms.ToArray();
    }
}
