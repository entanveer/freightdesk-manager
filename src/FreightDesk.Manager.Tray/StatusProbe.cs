using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using FreightDesk.Manager.Core.V0;

namespace FreightDesk.Manager.Tray;

/// <summary>
/// Read-only probes of the service. Shared with the Mac app; the parts that ask the operating system are in
/// StatusProbe.Windows.cs and StatusProbe.Mac.cs. Nothing here changes service state: the window and tray only look.
/// The <c>/health</c> request and the short <c>loadprinters</c> WebSocket use the same loopback endpoint
/// FDO pages use, with no Origin header (allowed unless originMode is <c>enforce</c>).
/// </summary>
internal sealed partial class StatusProbe : IDisposable
{
    private static readonly Uri HealthUri = new($"http://127.0.0.1:{AppInfo.Port}/health");
    private static readonly Uri SocketUri = new($"ws://127.0.0.1:{AppInfo.Port}/");

    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(3),
    };

    public async Task<StatusSnapshot> ProbeAsync(bool includePrinters, CancellationToken ct)
    {
        var service = QueryService();
        var listening = await IsListeningAsync(ct).ConfigureAwait(false);

        AgentHealth? health = null;
        string? healthProblem = null;
        if (listening)
        {
            try
            {
                using var resp = await _http.GetAsync(HealthUri, ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.Forbidden)
                    healthProblem = "Details hidden (origin policy is \"enforce\")";
                else if (!resp.IsSuccessStatusCode)
                    healthProblem = $"Port {AppInfo.Port} answered HTTP {(int)resp.StatusCode}; it may be held by another program";
                else
                    health = AgentHealth.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                healthProblem = $"Port {AppInfo.Port} is in use, but not by FreightDesk Manager (an old FreightDesk Print Manager?)";
            }
        }

        IReadOnlyList<PrinterRow>? printers = null;
        string? printerProblem = null;
        if (includePrinters)
        {
            IReadOnlyList<string>? servicePrinters = null;
            if (health is not null)
            {
                try
                {
                    servicePrinters = await LoadServicePrintersAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or JsonException or InvalidDataException && !ct.IsCancellationRequested)
                {
                    printerProblem = "The service did not return its printer list: " + ex.Message;
                }
            }
            else
            {
                printerProblem = ServiceUnreachable;
            }
            printers = MergePrinters(servicePrinters, SessionPrinters());
        }

        return new StatusSnapshot(DateTimeOffset.Now, service, listening, health, healthProblem, printers, printerProblem, ComPorts());
    }

    private static async Task<bool> IsListeningAsync(CancellationToken ct)
    {
        using var client = new TcpClient(AddressFamily.InterNetwork);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(1.5));
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, AppInfo.Port, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>Sends the v0 <c>loadprinters</c> frame, exactly as FDO does, and reads the names the service sees.</summary>
    private static async Task<IReadOnlyList<string>> LoadServicePrintersAsync(CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15)); // printer enumeration can be slow with network queues
        await ws.ConnectAsync(SocketUri, timeout.Token).ConfigureAwait(false);
        await ws.SendAsync("loadprinters"u8.ToArray(), WebSocketMessageType.Text, true, timeout.Token).ConfigureAwait(false);

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var r = await ws.ReceiveAsync(chunk, timeout.Token).ConfigureAwait(false);
            if (r.MessageType == WebSocketMessageType.Close) throw new InvalidDataException("connection closed");
            buffer.Write(chunk, 0, r.Count);
            if (buffer.Length > 4 * 1024 * 1024) throw new InvalidDataException("reply too large");
            if (r.EndOfMessage) break;
        }
        try
        {
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
        }
        catch (WebSocketException) { }

        return ParseLoadPrinters(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
    }

    internal static IReadOnlyList<string> ParseLoadPrinters(string reply)
    {
        using var doc = JsonDocument.Parse(PyRepr.ToJson(reply));
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return [];
        return data.EnumerateObject().Select(p => p.Name).ToList();
    }

    internal static IReadOnlyList<PrinterRow> MergePrinters(IReadOnlyList<string>? service, IReadOnlyList<string> session)
    {
        var rows = new List<PrinterRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in service ?? [])
            if (seen.Add(name)) rows.Add(new PrinterRow(name, true, session.Contains(name, StringComparer.OrdinalIgnoreCase)));
        foreach (var name in session)
            if (seen.Add(name)) rows.Add(new PrinterRow(name, service is null ? null : false, true));
        return rows;
    }

    public void Dispose() => _http.Dispose();
}
