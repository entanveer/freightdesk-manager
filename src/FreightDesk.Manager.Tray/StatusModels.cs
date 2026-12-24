using System.Text.Json;

namespace FreightDesk.Manager.Tray;

// Shared with the Mac app (FreightDesk.Manager.Mac links this file).

public enum PillKind { Neutral, Good, Warn, Bad }

internal enum ServiceState { NotInstalled, Stopped, Starting, Stopping, Running, Paused, Unknown }

internal sealed record ScaleEntry(string Port, string? Description, bool IsDefault);

/// <summary>The service's <c>GET /health</c> body (ProtocolEndpoint.HealthAsync).</summary>
internal sealed record AgentHealth(string Version, long UptimeSeconds, int Connections, int QueueDepth, int PrintsToday,
    string OriginMode, IReadOnlyList<ScaleEntry> Scales)
{
    public static AgentHealth Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var scales = new List<ScaleEntry>();
        if (r.TryGetProperty("scales", out var s) && s.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in s.EnumerateArray())
                scales.Add(new ScaleEntry(Str(e, "port") ?? "?", Str(e, "description"),
                    e.TryGetProperty("isDefault", out var d) && d.ValueKind == JsonValueKind.True));
        }
        return new AgentHealth(Str(r, "version") ?? "?", Num(r, "uptimeSeconds"), (int)Num(r, "connections"),
            (int)Num(r, "queueDepth"), (int)Num(r, "printsToday"), Str(r, "originMode") ?? "?", scales);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}

internal sealed record PrinterRow(string Name, bool? VisibleToService, bool VisibleToUser);

/// <summary>One refresh of everything the status window shows.</summary>
internal sealed record StatusSnapshot(
    DateTimeOffset At,
    ServiceState Service,
    bool PortListening,
    AgentHealth? Health,
    string? HealthProblem,
    IReadOnlyList<PrinterRow>? Printers,
    string? PrinterProblem,
    IReadOnlyList<string> ComPorts);

internal static class Dial
{
    /// <summary>A round full-scale value above the weight (10, 20, 50, 100, 200, 500...).</summary>
    internal static decimal FullScale(decimal v)
    {
        var steps = new[] { 1m, 2m, 5m };
        for (var mag = 10m; mag < 10_000_000m; mag *= 10)
            foreach (var s in steps)
                if (s * mag >= Math.Abs(v) * 1.25m) return s * mag;
        return 10_000_000m;
    }
}
