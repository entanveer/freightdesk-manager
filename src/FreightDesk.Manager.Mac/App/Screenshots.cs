using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using FreightDesk.Manager.Mac.Native;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>Developer aid: <c>--screenshot &lt;folder&gt;</c> takes a picture of every page with sample data, in light and dark mode. Works on Windows too.</summary>
internal static class Screenshots
{
    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        MainWindow.Live = Ui.Animate = false;
        Program.Build().SetupWithoutStarting();
        ScaleEntry[] scales = [new("COM3", "Fairbanks SCB-R9000 (COM3)", true)];
        PrinterRow[] printers = [new("HP LaserJet Pro M404", true, true), new("Zebra ZD421", true, true), new("Brother QL-1110NWB", true, true)];
        var good = new StatusSnapshot(DateTimeOffset.Now, ServiceState.Running, true, new AgentHealth(AppInfo.Version, 9240, 1, 0, 12, "log", scales), null, printers, null, ["COM3"]);
        var stopped = new StatusSnapshot(DateTimeOffset.Now, ServiceState.Stopped, false, null, null, [], null, []);

        var w = new MainWindow();
        w.Restore();
        LogEntry Log(int s, string level, string source, string text) => new(DateTimeOffset.Now.AddSeconds(s), level, source, text, "");
        w.Logs.Add([Log(-19, "Info", "Service.WebSocketServer", "Listening on ws://localhost:24444 (IPv4 + IPv6)"), Log(-16, "Info", "Scales.ScaleManager", "Detected a scale on COM3: fairbanks at 9600 8N1"),
            Log(-9, "Warning", "Printing.PrintQueue", "Job a1: download failed: HTTP 404"), Log(-5, "Error", "Printing.PrintQueue", "Job b2: Zebra ZD421 is out of paper"), Log(-2, "Info", "Printing.PrintQueue", "Job c3 printed on Zebra ZD421")]);
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            w.Apply(good, "Zebra ZD421");
            w.ShowUpdate(null);
            var page = 0;
            foreach (var name in new[] { "overview", "printers", "scales", "logs", "about" }) Save(name, page++);
            w.ShowUpdate("2.1.0", "Downloading 2.1.0… 45%", 45, busy: true);
            Save("updating", 4);
            w.ShowUpdate("2.1.0");
            w.Apply(stopped, null);
            Save("stopped", 0);
            Save("no-printers", 1);
            Save("no-scale", 2);

            void Save(string name, int index)
            {
                w.Select(index);
                w.Scales.ShowWeight(new LiveWeight("COM3", "12.40", "lb", true, "stable", null));
                Pump(OperatingSystem.IsMacOS() ? 700 : 60);
                var file = Path.Combine(folder, $"{theme.ToString()!.ToLowerInvariant()}-{name}.png");
                if (OperatingSystem.IsMacOS()) Process.Start("/usr/sbin/screencapture", ["-x", "-o", "-l", $"{Desktop.WindowNumber(w)}", file]).WaitForExit(); // with title bar and translucency
                else
                {
                    using var image = new RenderTargetBitmap(new PixelSize((int)w.Bounds.Width, (int)w.Bounds.Height));
                    image.Render(w);
                    image.Save(file, new PngBitmapEncoderOptions());
                }
            }
        }
        return 0;
    }

    private static void Pump(int milliseconds)
    {
        using var stop = new CancellationTokenSource(milliseconds);
        Dispatcher.UIThread.MainLoop(stop.Token);
    }
}
