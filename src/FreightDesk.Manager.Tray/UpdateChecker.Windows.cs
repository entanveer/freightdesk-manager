using System.Diagnostics;
using Microsoft.Win32;

namespace FreightDesk.Manager.Tray;

internal sealed partial class UpdateChecker
{
    private const string Os = "win";

    private static string InstallerName(string version) => $"FreightDeskManager-{version}-x64.msi";

    private static IEnumerable<string?> MachineBaseUrls() => [ReadReg(Registry.LocalMachine), ReadReg(Registry.CurrentUser)];

    private static string? ReadReg(RegistryKey hive)
    {
        try
        {
            using var key = hive.OpenSubKey(@"SOFTWARE\FreightDesk\Manager");
            return key?.GetValue("UpdateBaseUrl") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Runs <c>msiexec /i &lt;file&gt; /passive /norestart</c> elevated (UAC). The MSI closes this tray
    /// (CloseApplication), upgrades the service and starts the new tray when it finishes (LaunchTray).
    /// Returns false when the user declined UAC.
    /// </summary>
    public static bool LaunchInstaller(string msiPath)
    {
        var log = Path.ChangeExtension(msiPath, ".install.log");
        try
        {
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                Arguments = $"/i \"{msiPath}\" /passive /norestart /l*v \"{log}\"",
                Verb = "runas",
                UseShellExecute = true,
            });
            TrayLog.Info($"Started the installer {msiPath} (log {log})");
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: UAC declined
        {
            TrayLog.Info("Update: UAC prompt declined");
            return false;
        }
    }
}
