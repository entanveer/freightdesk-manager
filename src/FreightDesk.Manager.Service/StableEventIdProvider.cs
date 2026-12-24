using FreightDesk.Manager.Core.Logging;
using Serilog.Events;
using Serilog.Sinks.EventLog;

namespace FreightDesk.Manager.Service;

/// <summary>Stable Event Log IDs (area + level, see <see cref="EventIds"/>) instead of the sink's message-template hash.</summary>
internal sealed class StableEventIdProvider : IEventIdProvider
{
    public ushort ComputeEventId(LogEvent logEvent)
    {
        var source = logEvent.Properties.TryGetValue("SourceContext", out var v) && v is ScalarValue { Value: string s } ? s : null;
        return (ushort)EventIds.For(source, (int)logEvent.Level);
    }
}
