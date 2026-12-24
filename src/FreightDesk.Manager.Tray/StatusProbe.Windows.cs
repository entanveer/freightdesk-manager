using System.Drawing.Printing;
using System.ServiceProcess;
using Microsoft.Win32;

namespace FreightDesk.Manager.Tray;

internal sealed partial class StatusProbe
{
    private const string ServiceUnreachable = "Service not reachable: showing the printers of your Windows session only.";

    internal static ServiceState QueryService()
    {
        try
        {
            using var sc = new ServiceController(AppInfo.ServiceName);
            return sc.Status switch
            {
                ServiceControllerStatus.Running => ServiceState.Running,
                ServiceControllerStatus.Stopped => ServiceState.Stopped,
                ServiceControllerStatus.StartPending or ServiceControllerStatus.ContinuePending => ServiceState.Starting,
                ServiceControllerStatus.StopPending or ServiceControllerStatus.PausePending => ServiceState.Stopping,
                ServiceControllerStatus.Paused => ServiceState.Paused,
                _ => ServiceState.Unknown,
            };
        }
        catch (InvalidOperationException ex) when (ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 1060 })
        {
            return ServiceState.NotInstalled; // ERROR_SERVICE_DOES_NOT_EXIST
        }
        catch (InvalidOperationException)
        {
            return ServiceState.Unknown;
        }
    }

    private static List<string> SessionPrinters()
    {
        try
        {
            return PrinterSettings.InstalledPrinters.Cast<string>().ToList();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return []; // spooler stopped
        }
    }

    /// <summary>COM ports Windows has right now (the same registry list SerialPort.GetPortNames reads).</summary>
    private static List<string> ComPorts()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
            if (key is null) return [];
            return key.GetValueNames().Select(n => key.GetValue(n) as string).OfType<string>()
                .OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }
}
