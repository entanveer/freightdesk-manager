using System.Diagnostics;
using FreightDesk.Manager.Mac;
using FreightDesk.Manager.Mac.Agent;
using FreightDesk.Manager.Mac.App;
using FreightDesk.Manager.Mac.Printing;
using FreightDesk.Manager.Mac.Scales;
using Microsoft.Extensions.Logging.Abstractions;

namespace FreightDesk.Manager.Tray;

// The Mac halves of classes shared with the Windows tray.

internal sealed partial class StatusProbe
{
    private const string ServiceUnreachable = "The background service is not reachable. Showing the printers of this Mac.";
    private static readonly CupsCatalog Catalog = new(new SystemCommand(), TimeProvider.System, NullLogger<CupsCatalog>.Instance);

    internal static ServiceState QueryService() => LaunchAgent.Query();

    private static List<string> SessionPrinters() => Catalog.GetPrinterNames().ToList();

    private static List<string> ComPorts() => ConnectedPorts().Select(r => r.Com).ToList();

    /// <summary>Serial devices plugged in now, as numbered by the background part.</summary>
    internal static IEnumerable<PortRecord> ConnectedPorts() => PortRegistry.Read(AgentHost.PortsFile).Where(r => File.Exists(r.Path));
}

internal sealed partial class UpdateChecker
{
    private const string Os = "mac";

    private static string InstallerName(string version) => $"FreightDeskManager-{version}.pkg";

    private static IEnumerable<string?> MachineBaseUrls() => [];

    /// <summary>Opens the package in the Mac's Installer, which asks for a password and restarts the app at the end.</summary>
    public static void LaunchInstaller(string package)
    {
        TrayLog.Info($"Opening the installer {package}");
        Shell.Open(package);
    }
}

internal static class Shell
{
    public static void Open(string fileOrUrl) => Run(fileOrUrl);

    /// <summary>Selects a file in Finder.</summary>
    public static void Reveal(string file) => Run("-R", file);

    private static void Run(params string[] args)
    {
        try
        {
            using var _ = OperatingSystem.IsMacOS() ? Process.Start("/usr/bin/open", args) : null;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            TrayLog.Error("Could not open " + args[^1], ex);
        }
    }
}
