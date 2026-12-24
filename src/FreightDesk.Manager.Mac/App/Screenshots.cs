using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>Developer aid: <c>--screenshot &lt;folder&gt;</c> draws every page with sample data. Works on Windows too.</summary>
internal static class Screenshots
{
    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        AppBuilder.Configure<ManagerApp>().UsePlatformDetect().SetupWithoutStarting();
        ScaleEntry[] scales = [new("COM3", "Fairbanks SCB-R9000 (COM3)", true)];
        PrinterRow[] printers = [new("HP LaserJet Pro M404", true, true), new("Zebra ZD421", true, true)];
        var good = new StatusSnapshot(DateTimeOffset.Now, ServiceState.Running, true, new AgentHealth(AppInfo.Version, 9240, 1, 0, 12, "log", scales), null, printers, null, ["COM3"]);
        var stopped = new StatusSnapshot(DateTimeOffset.Now, ServiceState.Stopped, false, null, null, [], null, []);

        MainWindow.Live = false;
        var w = new MainWindow();
        w.Show();
        w.Apply(good, "Zebra ZD421");
        w.ShowWeight(new LiveWeight("COM3", "12.40", "lb", true, "stable", null));
        LogEntry Log(int s, string level, string source, string text) => new(DateTimeOffset.Now.AddSeconds(s), level, source, text, "");
        ((LogsPage)((Avalonia.Controls.DockPanel)w.LogsForScreenshot).Children[1]).Add([Log(-9, "Info", "Service.WebSocketServer", "Listening on ws://localhost:24444 (IPv4 + IPv6)"),
            Log(-6, "Info", "Scales.ScaleManager", "Detected a scale on COM3: fairbanks at 9600 8N1"), Log(-3, "Warning", "Printing.PrintQueue", "Job a1: download failed: HTTP 404"),
            Log(-2, "Info", "Printing.PrintQueue", "Job b2 printed on Zebra ZD421")]);
        foreach (var (name, page) in new[] { ("overview", 0), ("printers", 1), ("scales", 2), ("logs", 3), ("about", 4) }) Save(name, page);
        w.Apply(stopped, null);
        Save("stopped", 0);
        return 0;

        void Save(string name, int page)
        {
            w.Select(page);
            if (page is 0 or 2 && name != "stopped") w.ShowWeight(new LiveWeight("COM3", "12.40", "lb", true, "stable", null));
            Dispatcher.UIThread.RunJobs();
            using var image = new RenderTargetBitmap(new PixelSize((int)w.Bounds.Width, (int)w.Bounds.Height));
            image.Render(w);
            image.Save(Path.Combine(folder, name + ".png"), new PngBitmapEncoderOptions());
        }
    }
}
