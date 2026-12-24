using Microsoft.AspNetCore.Hosting;
using System.Net;
using System.Net.Sockets;
using FreightDesk.Manager.Protocol;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;

namespace FreightDesk.Manager.Service;

/// <summary>
/// Hosts Kestrel on <c>127.0.0.1</c> and <c>::1</c> (plan §1.6 fact 1, §3.1) inside the Windows service.
/// Kestrel cannot retry a failed bind, so it runs as an inner web app owned by this background
/// service: when the port is held (usually by a legacy agent) the owner is logged and the bind is
/// retried every 15 s while the service itself stays running, so SCM recovery never loops.
/// </summary>
internal sealed class WebSocketServer(
    ProtocolEndpoint endpoint,
    IOptionsMonitor<ServerOptions> options,
    ILoggerFactory loggerFactory) : BackgroundService
{
    private readonly ILogger _logger = loggerFactory.CreateLogger<WebSocketServer>();
    private readonly TaskCompletionSource<int> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes with the bound port once the server listens.</summary>
    public Task<int> Started => _started.Task;

    public bool IsListening { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var warned = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            var port = options.CurrentValue.Port;
            WebApplication? app = null;
            try
            {
                app = Build(port, stoppingToken);
                await app.StartAsync(stoppingToken).ConfigureAwait(false);
                var bound = BoundPort(app) ?? port;
                IsListening = true;
                _logger.LogInformation("Listening on ws://localhost:{Port} (IPv4{V6})", bound, options.CurrentValue.ListenIPv6 && Ipv6Available() ? " + IPv6" : " only");
                _started.TrySetResult(bound);
                try
                {
                    await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                IsListening = false;
                using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(20)); // shutdown budget (§3.1)
                await app.StopAsync(stopCts.Token).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested && IsBindFailure(ex))
            {
                var owner = TcpOwner.FindListener(port);
                if (!warned)
                {
                    _logger.LogError("Port {Port} is in use by {Process} (PID {Pid}). An older FreightDesk Print Manager may still be installed. Retrying every 15 s.",
                        port, owner?.ProcessName ?? "unknown", owner?.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?");
                    warned = true;
                }
            }
            finally
            {
                if (app is not null) await app.DisposeAsync().ConfigureAwait(false);
            }

            try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private WebApplication Build(int port, CancellationToken stopping)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(loggerFactory);
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 64 * 1024;
            k.Listen(IPAddress.Loopback, port);
            if (options.CurrentValue.ListenIPv6 && Ipv6Available()) k.Listen(IPAddress.IPv6Loopback, port);
        });

        var app = builder.Build();
        var o = options.CurrentValue;
        app.UseWebSockets(new WebSocketOptions
        {
            // Browsers answer pings; close only when pongs stop for ~90 s. No idle timeout (§1.5.1 rule 4).
            KeepAliveInterval = TimeSpan.FromSeconds(Math.Max(5, o.KeepAliveSeconds)),
            KeepAliveTimeout = TimeSpan.FromSeconds(60),
        });
        app.Run(ctx => endpoint.HandleAsync(ctx, stopping));
        return app;
    }

    private static int? BoundPort(WebApplication app)
    {
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses;
        var first = addresses?.FirstOrDefault();
        return first is not null && Uri.TryCreate(first, UriKind.Absolute, out var uri) ? uri.Port : null;
    }

    private static bool IsBindFailure(Exception ex) =>
        ex is IOException or SocketException or InvalidOperationException ||
        ex.GetType().Name.Contains("AddressInUse", StringComparison.Ordinal) ||
        (ex.InnerException is not null && IsBindFailure(ex.InnerException));

    private static bool Ipv6Available()
    {
        if (!Socket.OSSupportsIPv6) return false;
        try
        {
            using var probe = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
            probe.Bind(new IPEndPoint(IPAddress.IPv6Loopback, 0));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
