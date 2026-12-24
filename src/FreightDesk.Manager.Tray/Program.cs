using System.Diagnostics;
using System.Security.Principal;

namespace FreightDesk.Manager.Tray;

// FreightDesk Manager tray (plan §2.2, §7 item 3). One instance per user session; a second launch
// brings the first one's window forward and exits. "--background" (the HKLM Run value at logon)
// starts hidden in the notification area; any other launch (Start menu, end of install) shows the window.
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var options = TrayOptions.Parse(args);

        // Never run as SYSTEM or in Session 0: there is no desktop to show an icon on (the service lives there).
        if (!CanShowUi(out var why))
        {
            TrayLog.Warn($"Not starting: {why}");
            return 0;
        }

        // Developer aid: "--screenshot <folder>" renders every page to PNGs (default size; --min adds the minimum size) and exits.
        // It skips the single-instance lock and the print pipe, so it can run next to an installed tray.
        var shot = Array.IndexOf(args, "--screenshot");
        if (shot >= 0 && shot + 1 < args.Length)
        {
            ApplicationConfiguration.Initialize();
            Screenshots.Run(args[shot + 1], args.Contains("--min"));
            return 0;
        }

        // Developer aid: "--update-selftest <report.txt> [--as-version X.Y.Z]" checks for an update, downloads and verifies
        // the installer (sha256 + size) exactly like "Check for updates", writes a report and exits. It never runs msiexec.
        var self = Array.IndexOf(args, "--update-selftest");
        if (self >= 0 && self + 1 < args.Length)
        {
            var asv = Array.IndexOf(args, "--as-version");
            return UpdateSelfTest.Run(args[self + 1], asv >= 0 && asv + 1 < args.Length ? args[asv + 1] : AppInfo.Version);
        }

        using var instance = SingleInstance.Acquire();
        if (!instance.IsFirst)
        {
            if (!options.Background) instance.SignalFirst();
            return 0;
        }

        TrayLog.PurgeOld();
        TrayLog.Info($"Tray {AppInfo.Version} starting (background={options.Background}, session {Process.GetCurrentProcess().SessionId})");
        foreach (var removed in LegacyCleanup.RemoveStaleRunEntries())
            TrayLog.Info($"Removed stale HKCU Run value '{removed}' (Electron FreightDesk Print Manager 1.0.0)");

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => TrayLog.Error("Unhandled UI exception", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => TrayLog.Error("Unhandled exception", e.ExceptionObject as Exception);

        using var context = new TrayContext(options, instance);
        Application.Run(context);
        TrayLog.Info("Tray exited");
        return 0;
    }

    private static bool CanShowUi(out string reason)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.IsSystem) { reason = "running as LocalSystem"; return false; }
        if (Process.GetCurrentProcess().SessionId == 0) { reason = "running in Session 0"; return false; }
        if (!Environment.UserInteractive) { reason = "no interactive desktop"; return false; }
        reason = "";
        return true;
    }
}

/// <summary>Command line of the tray.</summary>
internal sealed record TrayOptions(bool Background)
{
    public static TrayOptions Parse(IEnumerable<string> args) =>
        new(args.Any(a => a.TrimStart('-', '/').Equals("background", StringComparison.OrdinalIgnoreCase)));
}
