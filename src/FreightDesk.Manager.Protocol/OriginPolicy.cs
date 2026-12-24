using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FreightDesk.Manager.Protocol;

public enum OriginMode { Off, Log, Enforce }

public enum OriginDecision { Allowed, AllowedButNotListed, Rejected }

/// <summary>
/// Optional origin check at the WebSocket handshake (decision D3, plan §9.2). Browsers always
/// send <c>Origin</c>; a missing one means a local non-browser client, allowed except in enforce mode.
/// </summary>
public sealed class OriginPolicy(IOptionsMonitor<ServerOptions> options, TimeProvider time, ILogger<OriginPolicy> logger)
{
    private readonly ConcurrentDictionary<string, (long Count, DateTimeOffset LastLogged)> _seen = new(StringComparer.OrdinalIgnoreCase);

    public static OriginMode ParseMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "off" => OriginMode.Off,
        "enforce" => OriginMode.Enforce,
        _ => OriginMode.Log,
    };

    public OriginMode Mode => ParseMode(options.CurrentValue.OriginMode);

    /// <summary>Counts of non-listed origins seen since start, for tray diagnostics.</summary>
    public IReadOnlyDictionary<string, long> UnlistedOrigins => _seen.ToDictionary(kv => kv.Key, kv => kv.Value.Count);

    public OriginDecision Evaluate(string? origin)
    {
        var mode = Mode;
        if (mode == OriginMode.Off) return OriginDecision.Allowed;

        if (string.IsNullOrEmpty(origin))
            return mode == OriginMode.Enforce ? Record("(none)", OriginDecision.Rejected) : OriginDecision.Allowed;

        var listed = FreightDesk.Manager.Core.WildcardList.Matches(options.CurrentValue.AllowedOrigins, origin);
        if (listed) return OriginDecision.Allowed;

        return Record(origin, mode == OriginMode.Enforce ? OriginDecision.Rejected : OriginDecision.AllowedButNotListed);
    }

    private OriginDecision Record(string origin, OriginDecision decision)
    {
        var now = time.GetUtcNow();
        var entry = _seen.AddOrUpdate(origin, _ => (1, DateTimeOffset.MinValue), (_, e) => (e.Count + 1, e.LastLogged));
        if (now - entry.LastLogged >= TimeSpan.FromMinutes(10))
        {
            _seen[origin] = (entry.Count, now);
            // Log mode never blocks, so an unlisted origin is routine (Information, file log only); only a real
            // rejection in enforce mode is a Warning in the Event Log.
            if (decision == OriginDecision.Rejected)
                logger.LogWarning("WebSocket from origin {Origin} rejected (not in server.allowedOrigins; seen {Count} times)", origin, entry.Count);
            else
                logger.LogInformation("WebSocket from origin {Origin} allowed but not in server.allowedOrigins (seen {Count} times)", origin, entry.Count);
        }
        return decision;
    }
}
