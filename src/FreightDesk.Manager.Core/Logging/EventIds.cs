namespace FreightDesk.Manager.Core.Logging;

/// <summary>
/// Stable Windows Event Log IDs (Application log, source "FreightDesk Manager"). The ID is
/// area + level, so it never changes when a message is reworded:
/// area 1000 service/host, 2000 WebSocket protocol, 3000 printing, 4000 scales, 5000 updates, 9000 other;
/// level +100 Information, +300 Warning, +400 Error, +500 Critical. Example: 3300 = printing warning.
/// Only Warning and above reach the Event Log; everything is in the file log.
/// </summary>
public static class EventIds
{
    public const int Service = 1000, Protocol = 2000, Printing = 3000, Scales = 4000, Updates = 5000, Other = 9000;
    public const int Information = 100, Warning = 300, Error = 400, Critical = 500;

    /// <summary>Area base for a logger category (SourceContext), e.g. "FreightDesk.Manager.Printing.PrintQueue" gives 3000.</summary>
    public static int AreaFor(string? sourceContext)
    {
        if (string.IsNullOrEmpty(sourceContext)) return Service;
        if (sourceContext.StartsWith("FreightDesk.Manager.Printing", StringComparison.Ordinal)) return Printing;
        if (sourceContext.StartsWith("FreightDesk.Manager.Scales", StringComparison.Ordinal)) return Scales;
        if (sourceContext.StartsWith("FreightDesk.Manager.Protocol", StringComparison.Ordinal)) return Protocol;
        if (sourceContext.Contains("Update", StringComparison.Ordinal)) return Updates;
        if (sourceContext.StartsWith("FreightDesk.Manager.Service", StringComparison.Ordinal) || sourceContext.StartsWith("Microsoft", StringComparison.Ordinal)) return Service;
        return Other;
    }

    /// <summary>0 Verbose/Debug, 2 Information, 3 Warning, 4 Error, 5 Fatal (Serilog/MEL ordering).</summary>
    public static int For(string? sourceContext, int level) => AreaFor(sourceContext) + level switch
    {
        >= 5 => Critical,
        4 => Error,
        3 => Warning,
        _ => Information,
    };
}
