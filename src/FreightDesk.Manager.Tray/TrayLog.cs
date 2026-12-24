using System.Globalization;

namespace FreightDesk.Manager.Tray;

/// <summary>
/// Per-user tray log, <c>%LOCALAPPDATA%\FreightDesk\Manager\logs\tray-yyyyMMdd.log</c> (plan §3.3).
/// Logging never throws.
/// </summary>
internal static class TrayLog
{
    private const int RetainDays = 14;
    private const long MaxBytes = 5 * 1024 * 1024;
    private static readonly Lock Gate = new();

    /// <summary>FDM_DATADIRECTORY moves it for development, together with the service's data.</summary>
    public static string Folder { get; } = Environment.GetEnvironmentVariable("FDM_DATADIRECTORY") is { Length: > 0 } root
        ? Path.Combine(root, "window", "logs")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FreightDesk", "Manager", "logs");

    public static void Info(string message) => Write("INF", message);
    public static void Warn(string message) => Write("WRN", message);
    public static void Error(string message, Exception? ex) => Write("ERR", ex is null ? message : $"{message}: {ex}");

    public static void PurgeOld()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var file in Directory.EnumerateFiles(Folder, "tray-*.log"))
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-RetainDays)) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void Write(string level, string message)
    {
        var now = DateTimeOffset.Now;
        var line = string.Create(CultureInfo.InvariantCulture, $"{now:yyyy-MM-dd HH:mm:ss.fff zzz} [{level}] {message}{Environment.NewLine}");
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                // Rolling: one file per day, capped at 5 MB (then tray-yyyyMMdd_1.log, _2, ...).
                var file = Path.Combine(Folder, string.Create(CultureInfo.InvariantCulture, $"tray-{now:yyyyMMdd}.log"));
                for (var n = 1; File.Exists(file) && new FileInfo(file).Length > MaxBytes && n < 100; n++)
                    file = Path.Combine(Folder, string.Create(CultureInfo.InvariantCulture, $"tray-{now:yyyyMMdd}_{n}.log"));
                File.AppendAllText(file, line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
