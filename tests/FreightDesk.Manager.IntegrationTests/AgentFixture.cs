using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using FreightDesk.Manager.Core;
using FreightDesk.Manager.Core.Printing;
using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Core.V0;
using FreightDesk.Manager.Protocol;
using FreightDesk.Manager.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FreightDesk.Manager.IntegrationTests;

public sealed class FakePrinters : IPrinterCatalog
{
    public List<string> Names { get; } = ["ZDesigner ZD420-203dpi ZPL", @"\\printsrv\HP LaserJet 4th floor"];
    public IReadOnlyList<string> GetPrinterNames() => Names;
    public IReadOnlyList<string>? GetPaperNames(string printer) => Names.Contains(printer) ? ["Letter", "4x6"] : null;
}

public sealed class FakePrintService : IPrintService
{
    public ConcurrentQueue<V0PrintRequest> Requests { get; } = new();
    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    public async Task<PrintOutcome> PrintAsync(V0PrintRequest request, RequestContext context, CancellationToken ct)
    {
        Requests.Enqueue(request);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        return request.Printer == "missing" ? new PrintOutcome(PrintOutcomeCode.PrinterNotFound) : PrintOutcome.Printed;
    }
}

public sealed class FakeScales : IScaleService
{
    public List<ScaleListEntry> Scales { get; } = [];
    public ScaleReading? Reading { get; set; }
    public event Action? ScalesChanged;
    public void RaiseChanged() => ScalesChanged?.Invoke();
    public IReadOnlyList<ScaleListEntry> ListScales() => Scales.ToList();

    public ReadWeightResult ReadWeight(string port, SerialLineSettings line) =>
        Reading is { } r && Scales.Any(s => s.Port == port) ? new ReadWeightResult(port, r, null) : ReadWeightResult.Fail(port, ScaleErrorCodes.NotFound);
}

/// <summary>The real host, Kestrel and protocol stack on a random loopback port, with fake printers and scales.</summary>
public sealed class AgentFixture : IAsyncLifetime
{
    private IHost? _host;

    public FakePrinters Printers { get; } = new();
    public FakePrintService Printing { get; } = new();
    public FakeScales Scales { get; } = new();
    public ServerOptions Server { get; } = new() { Port = 0, ListenIPv6 = false };
    public int Port { get; private set; }

    public async Task InitializeAsync()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IPrinterCatalog>(Printers);
        builder.Services.AddSingleton<IPrintService>(Printing);
        builder.Services.AddSingleton<IScaleService>(Scales);
        builder.Services.AddSingleton<Microsoft.Extensions.Options.IOptionsMonitor<ServerOptions>>(new Monitor<ServerOptions>(Server));
        builder.Services.AddProtocol();
        _host = builder.Build();
        await _host.StartAsync();
        Port = await _host.Services.GetRequiredService<WebSocketServer>().Started.WaitAsync(TimeSpan.FromSeconds(10));
    }

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
    }

    public async Task<Client> ConnectAsync(string? origin = null, string path = "/")
    {
        var ws = new ClientWebSocket();
        if (origin is not null) ws.Options.SetRequestHeader("Origin", origin);
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{Port}{path}"), CancellationToken.None);
        return new Client(ws);
    }

    private sealed class Monitor<T>(T value) : Microsoft.Extensions.Options.IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

/// <summary>A browser-like client: sends what <c>WebSocket.send(array)</c> sends and collects every reply.</summary>
public sealed class Client : IAsyncDisposable
{
    private readonly ClientWebSocket _ws;
    private readonly BlockingCollection<string> _received = new();
    private readonly Task _pump;

    public Client(ClientWebSocket ws)
    {
        _ws = ws;
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>Like FDO: <c>socket.send(["print", printer, paper, url, type])</c> → comma-joined text.</summary>
    public Task SendArrayAsync(params string?[] fields) => SendAsync(string.Join(',', fields.Select(f => f ?? "")));

    public Task SendAsync(string text) =>
        _ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    public string Receive(int timeoutMs = 5000) =>
        _received.TryTake(out var msg, timeoutMs) ? msg : throw new TimeoutException("No frame received.");

    public bool TryReceive(int timeoutMs, out string? msg) => _received.TryTake(out msg, timeoutMs);

    private async Task PumpAsync()
    {
        var buffer = new byte[65536];
        try
        {
            while (_ws.State == WebSocketState.Open)
            {
                var sb = new StringBuilder();
                WebSocketReceiveResult r;
                do
                {
                    r = await _ws.ReceiveAsync(buffer, CancellationToken.None);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    sb.Append(Encoding.UTF8.GetString(buffer, 0, r.Count));
                } while (!r.EndOfMessage);
                _received.Add(sb.ToString());
            }
        }
        catch (WebSocketException) { }
    }

    public async ValueTask DisposeAsync()
    {
        try { await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); } catch (WebSocketException) { }
        await _pump.WaitAsync(TimeSpan.FromSeconds(5));
        _ws.Dispose();
    }
}
