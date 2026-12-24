using System.Collections.Concurrent;
using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Core.V0;
using Microsoft.Extensions.Logging;

namespace FreightDesk.Manager.Protocol;

/// <summary>
/// Live connections. Fans out the hot-plug <c>scales</c> push (plan §4.6 rule 3) to connections
/// that sent <c>scales</c> before, and nowhere else.
/// </summary>
public sealed class SessionRegistry : IDisposable
{
    private readonly ConcurrentDictionary<string, ProtocolSession> _sessions = new();
    private readonly IScaleService _scales;
    private readonly ILogger<SessionRegistry> _logger;
    private long _sequence;

    public SessionRegistry(IScaleService scales, ILogger<SessionRegistry> logger)
    {
        _scales = scales;
        _logger = logger;
        _scales.ScalesChanged += OnScalesChanged;
    }

    public int Count => _sessions.Count;

    public string NextConnectionId() => "c" + Interlocked.Increment(ref _sequence).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public void Add(ProtocolSession session) => _sessions[session.Context.ConnectionId] = session;

    public void Remove(ProtocolSession session) => _sessions.TryRemove(session.Context.ConnectionId, out _);

    private void OnScalesChanged()
    {
        var targets = _sessions.Values.Where(s => s.WantsScalePush).ToList();
        if (targets.Count == 0) return;
        var frame = V0Replies.Scales(_scales.ListScales());
        foreach (var s in targets) s.TrySend(frame);
        _logger.LogInformation("Pushed scale list change to {Count} connection(s)", targets.Count);
    }

    public void Dispose() => _scales.ScalesChanged -= OnScalesChanged;
}
