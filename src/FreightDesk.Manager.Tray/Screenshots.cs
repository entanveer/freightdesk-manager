using System.Drawing.Imaging;

namespace FreightDesk.Manager.Tray;

/// <summary>
/// Developer aid ("--screenshot &lt;folder&gt; [--min]"): renders every page of the status window at the default size
/// (and at the minimum size with --min) to PNGs and exits.
/// </summary>
internal static class Screenshots
{
    public static void Run(string folder, bool includeMinimum)
    {
        Directory.CreateDirectory(folder);
        using var probe = new StatusProbe();
        var snapshot = probe.ProbeAsync(includePrinters: true, CancellationToken.None).GetAwaiter().GetResult();
        using var form = new StatusForm { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) };
        form.Show();
        form.Apply(snapshot);
        var pages = new[] { "overview", "printers", "scales", "logs", "about" };
        var sizes = new List<(Size Size, string Tag)> { (new Size(940, 640), "default") };
        if (includeMinimum) sizes.Add((form.MinimumSize, "minimum"));
        foreach (var (size, tag) in sizes)
        {
            if (tag == "minimum") form.Size = form.MinimumSize;
            else form.ClientSize = size;
            for (var i = 0; i < pages.Length; i++)
            {
                form.ShowPage(i);
                Pump(i is 0 or 2 ? 4000 : 900); // let the live weight and the logs load
                using var bmp = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
                bmp.Save(Path.Combine(folder, $"{tag}-{i + 1}-{pages[i]}.png"), ImageFormat.Png);
            }
        }
        form.AllowClose();
        form.Close();
    }

    private static void Pump(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            Application.DoEvents();
            Thread.Sleep(30);
        }
    }
}
