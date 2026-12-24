using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using FreightDesk.Manager.Core.V0;

namespace FreightDesk.Manager.Tray;

/// <summary>One live reading from the service's v0 <c>read_weight</c> reply.</summary>
internal sealed record LiveWeight(string Port, string? Weight, string? Unit, bool Stable, string? Status, string? Error);

/// <summary>
/// Polls <c>read_weight,&lt;port&gt;,9600,8,N,1</c> on the service's WebSocket (exactly what FDO's scale.js sends)
/// while the Scales page is visible. Read-only: it never opens a COM port itself.
/// </summary>
internal sealed class ScaleLiveReader : IDisposable
{
    private static readonly Uri SocketUri = new($"ws://127.0.0.1:{AppInfo.Port}/");
    private CancellationTokenSource? _cts;

    public event Action<LiveWeight>? Reading;

    public string? Port { get; private set; }

    public bool Active => _cts is not null;

    public void Start(string port)
    {
        if (Port == port && _cts is not null) return;
        Stop();
        Port = port;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => LoopAsync(port, ct), ct);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    private async Task LoopAsync(string port, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var ws = new ClientWebSocket();
                await ws.ConnectAsync(SocketUri, ct).ConfigureAwait(false);
                var frame = Encoding.UTF8.GetBytes($"read_weight,{port},9600,8,N,1");
                var buf = new byte[8192];
                while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
                {
                    await ws.SendAsync(frame, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    var r = await ws.ReceiveAsync(buf, timeout.Token).ConfigureAwait(false);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    Reading?.Invoke(Parse(port, Encoding.UTF8.GetString(buf, 0, r.Count)));
                    await Task.Delay(400, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
            {
                Reading?.Invoke(new LiveWeight(port, null, null, false, null, "SERVICE_UNREACHABLE"));
            }
            try { await Task.Delay(2000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        }
    }

    internal static LiveWeight Parse(string port, string reply)
    {
        try
        {
            using var doc = JsonDocument.Parse(PyRepr.ToJson(reply));
            var root = doc.RootElement;
            var error = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            if (!root.TryGetProperty("data", out var d) || d.ValueKind != JsonValueKind.Object)
                return new LiveWeight(port, null, null, false, null, error ?? "NO_DATA");
            string? S(string n) => d.TryGetProperty(n, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()) : null;
            return new LiveWeight(port, S("weight"), S("unit"), string.Equals(S("stable"), "true", StringComparison.OrdinalIgnoreCase), S("status"), error);
        }
        catch (JsonException)
        {
            return new LiveWeight(port, null, null, false, null, "BAD_REPLY");
        }
    }

    public void Dispose() => Stop();
}
