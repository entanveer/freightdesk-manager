using System.Globalization;
using System.Reflection;

namespace FreightDesk.Manager.Tray;

/// <summary>Mac version of the names and paths the shared window code uses.</summary>
internal static class AppInfo
{
    public const string ProductName = "FreightDesk Manager";

    public static string ServiceLogs { get; } = Path.Combine(FreightDesk.Manager.Mac.Agent.AgentHost.DataRoot, "logs");

    public static int Port { get; } = int.TryParse(Environment.GetEnvironmentVariable("FDM_TRAY_PORT"), out var p) && p is > 0 and < 65536 ? p : 24444;

    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static string FormatUptime(long seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalDays >= 1 ? string.Create(CultureInfo.CurrentCulture, $"{(int)t.TotalDays} d {t.Hours} h")
            : t.TotalHours >= 1 ? string.Create(CultureInfo.CurrentCulture, $"{t.Hours} h {t.Minutes} min")
            : string.Create(CultureInfo.CurrentCulture, $"{t.Minutes} min");
    }
}
