using Microsoft.Win32;

namespace FreightDesk.Manager.Tray;

/// <summary>
/// The Electron FreightDesk Print Manager 1.0.0 registered itself per user under HKCU\…\Run (plan §6,
/// legacy migration step 3). A per-machine MSI cannot reach every user's hive, so the tray removes those
/// values for its own user on each start. Only values that still point at the Electron exe are touched.
/// </summary>
internal static class LegacyCleanup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string LegacyExeName = "FreightDesk Print Manager.exe";
    internal static readonly string[] RunValueNames = ["online.freightdesk.printeragent", "FreightDesk Print Manager"];

    internal static bool IsLegacyCommand(string? command) =>
        command is not null && command.Contains(LegacyExeName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Deletes the stale values and returns their names.</summary>
    public static IReadOnlyList<string> RemoveStaleRunEntries()
    {
        var removed = new List<string>();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null) return removed;
            foreach (var name in RunValueNames)
            {
                if (!IsLegacyCommand(key.GetValue(name) as string)) continue;
                key.DeleteValue(name, throwOnMissingValue: false);
                removed.Add(name);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            TrayLog.Warn($"Could not clean HKCU Run: {ex.Message}");
        }
        return removed;
    }
}
