using System.IO.Ports;
using System.Management;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace FreightDesk.Manager.Scales.Io;

/// <summary>A COM port present on the machine.</summary>
public sealed record PortInfo(string Name, string? FriendlyName, string? PnpDeviceId)
{
    /// <summary>Bluetooth serial and modem ports are never probed or opened on behalf of a web page (plan §5.3, Q12).</summary>
    public bool Excluded =>
        (PnpDeviceId?.StartsWith("BTHENUM", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (FriendlyName?.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (FriendlyName?.Contains("Modem", StringComparison.OrdinalIgnoreCase) ?? false);
}

public interface IPortInventory
{
    IReadOnlyList<PortInfo> GetPorts();
}

/// <summary>
/// COM ports from <see cref="SerialPort.GetPortNames"/>, enriched with friendly names from WMI
/// <c>Win32_PnPEntity</c> (plan §5.3 port inventory). WMI failures degrade to names only.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WmiPortInventory(ILogger<WmiPortInventory> logger) : IPortInventory
{
    private bool _wmiWarned;

    [GeneratedRegex(@"\((COM\d+)\)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ComInName();

    public IReadOnlyList<PortInfo> GetPorts()
    {
        var names = SerialPort.GetPortNames().Select(PortNames.Normalize).Where(PortNames.IsComPort).Distinct().ToList();
        var details = new Dictionary<string, (string Friendly, string? Pnp)>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var searcher = new ManagementObjectSearcher(
                // Any device whose name carries "(COMn)": the Ports and Modem classes, plus virtual drivers with their
                // own class (com0com is "CNCPorts").
                "SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE PNPClass = 'Ports' OR PNPClass = 'Modem' OR Name LIKE '%(COM%'");
            searcher.Options.Timeout = TimeSpan.FromSeconds(5);
            foreach (var obj in searcher.Get())
            {
                using (obj)
                {
                    var friendly = obj["Name"] as string;
                    if (friendly is null) continue;
                    var m = ComInName().Match(friendly);
                    if (m.Success) details[m.Groups[1].Value.ToUpperInvariant()] = (friendly, obj["PNPDeviceID"] as string);
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            if (!_wmiWarned)
            {
                logger.LogInformation(ex, "WMI port query failed; COM ports are listed without friendly names");
                _wmiWarned = true;
            }
        }

        return names
            .OrderBy(n => int.Parse(n.AsSpan(3), System.Globalization.CultureInfo.InvariantCulture))
            .Select(n => details.TryGetValue(n, out var d) ? new PortInfo(n, d.Friendly, d.Pnp) : new PortInfo(n, null, null))
            .ToList();
    }
}
