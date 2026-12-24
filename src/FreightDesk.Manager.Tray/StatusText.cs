using System.Globalization;

namespace FreightDesk.Manager.Tray;

/// <summary>Wording shared by the tray tooltip, the menu's status line and the window.</summary>
internal static class StatusText
{
    /// <summary>NotifyIcon tooltips are cut at 127 characters; stay well below.</summary>
    public const int MaxTooltip = 63;

    public static string Service(ServiceState state) => state switch
    {
        ServiceState.Running => "Running",
        ServiceState.Stopped => "Stopped",
        ServiceState.Starting => "Starting…",
        ServiceState.Stopping => "Stopping…",
        ServiceState.Paused => "Paused",
        ServiceState.NotInstalled => "Not installed",
        _ => "Unknown",
    };

    /// <summary>One line, e.g. "Service running · 2 pages connected".</summary>
    public static string Summary(StatusSnapshot? s)
    {
        if (s is null) return "Checking…";
        if (s.Service != ServiceState.Running) return "Service " + Service(s.Service).ToLower(CultureInfo.CurrentCulture).TrimEnd('…');
        if (!s.PortListening) return "Service running · port not open";
        if (s.Health is null) return "Service running · port in use";
        return s.Health.Connections switch
        {
            0 => "Service running · no page connected",
            1 => "Service running · 1 page connected",
            var n => string.Create(CultureInfo.CurrentCulture, $"Service running · {n} pages connected"),
        };
    }

    public static string Tooltip(StatusSnapshot? s) => Tooltip(s, null);

    /// <summary>Short tray tooltip, e.g. "FreightDesk Manager\nRunning · 1 tab · 12.40 lb".</summary>
    public static string Tooltip(StatusSnapshot? s, string? weight)
    {
        string line;
        if (s is null) line = "Checking…";
        else if (s.Service != ServiceState.Running) line = "Service " + Service(s.Service).ToLower(CultureInfo.CurrentCulture).TrimEnd('…');
        else if (!s.PortListening || s.Health is null) line = "Running · port problem";
        else line = "Running · " + (s.Health.Connections == 1 ? "1 tab" : string.Create(CultureInfo.CurrentCulture, $"{s.Health.Connections} tabs"))
            + (weight is null ? "" : " · " + weight);
        var text = AppInfo.ProductName + "\n" + line;
        return text.Length <= MaxTooltip ? text : text[..MaxTooltip];
    }

    /// <summary>Health colour for the tray icon dot: green running and reachable, amber running with a problem, red not running.</summary>
    public static PillKind Health(StatusSnapshot? s) =>
        s is null ? PillKind.Neutral
        : s.Service != ServiceState.Running ? (s.Service is ServiceState.Starting or ServiceState.Stopping ? PillKind.Warn : PillKind.Bad)
        : s.PortListening && s.Health is not null ? PillKind.Good : PillKind.Warn;

    public static string Listening(StatusSnapshot s) =>
        s.PortListening
            ? string.Create(CultureInfo.CurrentCulture, $"Listening on ws://localhost:{AppInfo.Port}")
            : string.Create(CultureInfo.CurrentCulture, $"Not listening on port {AppInfo.Port}");
}
