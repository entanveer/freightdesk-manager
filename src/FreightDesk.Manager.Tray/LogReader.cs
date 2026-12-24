using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace FreightDesk.Manager.Tray;

internal sealed record LogEntry(DateTimeOffset Time, string Level, string Source, string Message, string File);

/// <summary>
/// Reads the service log (%ProgramData%\FreightDesk\Manager\logs\service-*.log, readable by Users) and the tray
/// log (%LOCALAPPDATA%\FreightDesk\Manager\logs\tray-*.log) incrementally: only bytes appended since the last read.
/// </summary>
internal sealed partial class LogReader
{
    public const int MaxEntries = 5000;
    public static string ServiceFolder { get; } = AppInfo.ServiceLogs;

    private readonly Dictionary<string, long> _offsets = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2}) \[(\w{3})\] (.*)$")]
    private static partial Regex LineRegex();

    public string? LastError { get; private set; }

    /// <summary>New entries since the previous call (on the first call, the tail of the last two days' files).</summary>
    public List<LogEntry> ReadNew()
    {
        var result = new List<LogEntry>();
        LastError = null;
        foreach (var (folder, pattern, source) in new[] { (ServiceFolder, "service-*.log", "service"), (TrayLog.Folder, "tray-*.log", "tray") })
        {
            List<string> files;
            try
            {
                if (!Directory.Exists(folder)) continue;
                files = Directory.EnumerateFiles(folder, pattern)
                    .Where(f => File.GetLastWriteTime(f) > DateTime.Now.AddDays(-2)).OrderBy(File.GetLastWriteTimeUtc).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LastError = $"Cannot read {folder}: {ex.Message}";
                continue;
            }
            foreach (var f in files) ReadFile(f, source, result);
        }
        result.Sort((a, b) => a.Time.CompareTo(b.Time));
        return result;
    }

    private void ReadFile(string path, string defaultSource, List<LogEntry> into)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var start = _offsets.TryGetValue(path, out var o) && o <= fs.Length ? o : Math.Max(0, fs.Length - 1024 * 1024);
            if (start == fs.Length) return;
            fs.Seek(start, SeekOrigin.Begin);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            var text = sr.ReadToEnd();
            var cut = text.LastIndexOf('\n');
            if (cut < 0) return; // partial line; wait for the rest
            _offsets[path] = start + Encoding.UTF8.GetByteCount(text.AsSpan(0, cut + 1));
            LogEntry? current = null;
            var name = Path.GetFileName(path);
            foreach (var raw in text[..(cut + 1)].Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                var m = LineRegex().Match(line);
                if (m.Success)
                {
                    if (current is not null) into.Add(current);
                    var rest = m.Groups[3].Value;
                    var source = defaultSource;
                    var colon = rest.IndexOf(": ", StringComparison.Ordinal);
                    if (defaultSource == "service" && colon > 0 && !rest[..colon].Contains(' ', StringComparison.Ordinal))
                    {
                        source = rest[..colon].Replace("FreightDesk.Manager.", "", StringComparison.Ordinal);
                        rest = rest[(colon + 2)..];
                    }
                    current = new LogEntry(DateTimeOffset.ParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture),
                        Normalise(m.Groups[2].Value), source, rest, name);
                }
                else if (current is not null && line.Length > 0)
                {
                    current = current with { Message = current.Message + Environment.NewLine + line };
                }
            }
            if (current is not null) into.Add(current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = $"Cannot read {Path.GetFileName(path)}: {ex.Message}";
        }
    }

    private static string Normalise(string l) => l.ToUpperInvariant() switch
    {
        "INF" => "Info", "WRN" => "Warning", "ERR" => "Error", "FTL" => "Error", "DBG" => "Debug", "VRB" => "Debug", _ => l,
    };

    /// <summary>Zips the last 7 days of service and tray logs for support.</summary>
    public static void ExportZip(string destination)
    {
        if (File.Exists(destination)) File.Delete(destination);
        using var zip = ZipFile.Open(destination, ZipArchiveMode.Create);
        foreach (var (folder, prefix) in new[] { (ServiceFolder, "service"), (TrayLog.Folder, "tray") })
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var f in Directory.EnumerateFiles(folder, "*.log").Where(f => File.GetLastWriteTime(f) > DateTime.Now.AddDays(-7)))
            {
                try
                {
                    using var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var dst = zip.CreateEntry($"{prefix}/{Path.GetFileName(f)}").Open();
                    src.CopyTo(dst);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        using var info = new StreamWriter(zip.CreateEntry("info.txt").Open());
        info.WriteLine($"FreightDesk Manager tray {AppInfo.Version}");
        info.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Exported {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} on {Environment.MachineName} ({Environment.OSVersion})"));
    }
}
