using Avalonia;
using Avalonia.Media;
using FreightDesk.Manager.Mac.Agent;
using FreightDesk.Manager.Mac.App;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--agent")) return AgentHost.RunAsync(args).GetAwaiter().GetResult();

        var shot = Array.IndexOf(args, "--screenshot");
        if (shot >= 0 && shot + 1 < args.Length) return Screenshots.Run(args[shot + 1]);

        if (!SingleInstance.Acquire())
        {
            if (!args.Contains("--background")) SingleInstance.AskToShow();
            return 0;
        }
        TrayLog.PurgeOld();
        TrayLog.Info($"Window {AppInfo.Version} starting");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => TrayLog.Error("Unhandled exception", e.ExceptionObject as Exception);
        ManagerApp.StartHidden = args.Contains("--background"); // at login
        return Build().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>The Dock icon comes and goes with the window (Native.Desktop), so the app starts without one.</summary>
    internal static AppBuilder Build()
    {
        var builder = AppBuilder.Configure<ManagerApp>().UsePlatformDetect().With(new MacOSPlatformOptions { ShowInDock = false });
        return OperatingSystem.IsMacOS() ? builder.With(new FontManagerOptions { DefaultFamilyName = ".AppleSystemUIFont" }) : builder;
    }
}
