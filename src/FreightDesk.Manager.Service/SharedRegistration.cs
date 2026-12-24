using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Printing;
using FreightDesk.Manager.Protocol;
using FreightDesk.Manager.Scales;
using Microsoft.Extensions.Options;

namespace FreightDesk.Manager.Service;

/// <summary>Wiring that is the same on Windows and on the Mac (FreightDesk.Manager.Mac links this file).</summary>
internal static class SharedRegistration
{
    public static IServiceCollection AddLabelDownloader(this IServiceCollection services)
    {
        services.AddSingleton(sp => new LabelDownloader(
            new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false, // redirects are re-checked against the allowlist (§3.6.2)
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                UseCookies = false,
            })
            { Timeout = Timeout.InfiniteTimeSpan },
            sp.GetRequiredService<IOptionsMonitor<DownloadOptions>>(),
            sp.GetRequiredService<ILogger<LabelDownloader>>()));
        return services;
    }

    /// <summary>Protocol and server wiring, shared with the integration tests (which supply fakes for the rest).</summary>
    public static IServiceCollection AddProtocol(this IServiceCollection services)
    {
        services.AddSingleton<OriginPolicy>();
        services.AddSingleton<V0Dispatcher>();
        services.AddSingleton<SessionRegistry>();
        services.AddSingleton(sp => new ProtocolEndpoint(
            sp.GetRequiredService<V0Dispatcher>(),
            sp.GetRequiredService<OriginPolicy>(),
            sp.GetRequiredService<SessionRegistry>(),
            sp.GetRequiredService<IOptionsMonitor<ServerOptions>>(),
            sp.GetRequiredService<IScaleService>(),
            sp.GetService<PrintQueue>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<WebSocketServer>();
        services.AddHostedService(sp => sp.GetRequiredService<WebSocketServer>());
        return services;
    }
}

/// <summary>Starts and stops the scale manager with the host.</summary>
internal sealed class ScaleManagerHost(ScaleManager manager) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => manager.StartAsync(CancellationToken.None);
    public async Task StopAsync(CancellationToken cancellationToken) => await manager.DisposeAsync().ConfigureAwait(false);
}
