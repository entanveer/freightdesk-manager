using System.Globalization;
using System.Reflection;

namespace FreightDesk.Manager.Tray;

internal static class AppInfo
{
    public const string ProductName = "FreightDesk Manager";
    public const string ServiceName = "FreightDeskManager";

    public static string ServiceLogs { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FreightDesk", "Manager", "logs");

    /// <summary>Service port. FDM_TRAY_PORT overrides it for development (a test service on another port).</summary>
    public static int Port { get; } = int.TryParse(Environment.GetEnvironmentVariable("FDM_TRAY_PORT"), out var p) && p is > 0 and < 65536 ? p : 24444;

    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    /// <summary>The FreightDesk icon at the size nearest to <paramref name="size"/> pixels.</summary>
    public static Icon LoadIcon(int size)
    {
        using var stream = typeof(AppInfo).Assembly.GetManifestResourceStream("FreightDesk.Manager.Tray.freightdesk.ico")
            ?? throw new InvalidOperationException("Embedded icon missing");
        return new Icon(stream, size, size);
    }

    public static string FormatUptime(long seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalDays >= 1
            ? string.Create(CultureInfo.CurrentCulture, $"{(int)t.TotalDays} d {t.Hours} h")
            : t.TotalHours >= 1
                ? string.Create(CultureInfo.CurrentCulture, $"{t.Hours} h {t.Minutes} min")
                : string.Create(CultureInfo.CurrentCulture, $"{t.Minutes} min");
    }
}
