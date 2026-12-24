using System.Globalization;
using System.Runtime.InteropServices;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>The launchd job that keeps the background part running. The installer puts its file in /Library/LaunchAgents.</summary>
internal static partial class LaunchAgent
{
    public const string Label = "online.freightdesk.manager.agent";
    private const string PlistFile = "/Library/LaunchAgents/" + Label + ".plist";

    [LibraryImport("libc", EntryPoint = "getuid")]
    private static partial uint GetUid();

    private static string Domain => "gui/" + GetUid().ToString(CultureInfo.InvariantCulture);

    public static ServiceState Query()
    {
        if (!OperatingSystem.IsMacOS()) return ServiceState.Unknown;
        if (!File.Exists(PlistFile)) return ServiceState.NotInstalled;
        try
        {
            return ParseState(new SystemCommand().Run("/bin/launchctl", ["print", $"{Domain}/{Label}"]));
        }
        catch (IOException)
        {
            return ServiceState.Stopped; // not loaded
        }
    }

    /// <summary>The job's own state is the first <c>state =</c> line; nested sections repeat the word.</summary>
    internal static ServiceState ParseState(string text)
    {
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("state = ", StringComparison.Ordinal));
        return line switch
        {
            "state = running" => ServiceState.Running,
            "state = spawn scheduled" or "state = xpcproxy" => ServiceState.Starting, // macOS checks a newly installed program first
            null => ServiceState.Unknown,
            _ => ServiceState.Stopped,
        };
    }

    public static void Start()
    {
        var launchctl = new SystemCommand();
        // The job stays disabled if it was ever turned off, and bootstrap fails when it is already loaded.
        foreach (var args in new string[][] { ["enable", $"{Domain}/{Label}"], ["bootstrap", Domain, PlistFile], ["kickstart", $"{Domain}/{Label}"] })
        {
            try
            {
                launchctl.Run("/bin/launchctl", args);
            }
            catch (IOException ex)
            {
                TrayLog.Info($"launchctl {args[0]}: {ex.Message}");
            }
        }
    }
}
