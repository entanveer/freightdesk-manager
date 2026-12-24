namespace FreightDesk.Manager.Tray;

/// <summary>How log entries are grouped and named. Shared with the Mac app.</summary>
internal static class LogView
{
    /// <summary>Consecutive entries with the same level, source and message become one row with a count (newest time kept).</summary>
    internal static List<(LogEntry Entry, int Count, int Index)> Collapse(IReadOnlyList<LogEntry> entries)
    {
        var rows = new List<(LogEntry Entry, int Count, int Index)>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (rows.Count > 0)
            {
                var last = rows[^1];
                if (last.Entry.Level == e.Level && last.Entry.Source == e.Source && last.Entry.Message == e.Message)
                {
                    rows[^1] = (e, last.Count + 1, last.Index);
                    continue;
                }
            }
            rows.Add((e, 1, i));
        }
        return rows;
    }

    /// <summary>Short area names for the Source column: Scale, Printer, Socket, Update, Tray or Service.</summary>
    internal static string ShortSource(string source)
    {
        if (source == "tray") return "Tray";
        if (source.Contains("Scale", StringComparison.OrdinalIgnoreCase)) return "Scale";
        if (source.Contains("Print", StringComparison.OrdinalIgnoreCase) || source.Contains("Label", StringComparison.OrdinalIgnoreCase)) return "Printer";
        if (source.Contains("Update", StringComparison.OrdinalIgnoreCase)) return "Update";
        if (source.Contains("Protocol", StringComparison.OrdinalIgnoreCase) || source.Contains("Socket", StringComparison.OrdinalIgnoreCase)
            || source.Contains("Endpoint", StringComparison.OrdinalIgnoreCase) || source.Contains("Session", StringComparison.OrdinalIgnoreCase)) return "Socket";
        return "Service";
    }

    internal static int Rank(string level) => level switch { "Error" => 3, "Warning" => 2, "Info" => 1, _ => 0 };
}
