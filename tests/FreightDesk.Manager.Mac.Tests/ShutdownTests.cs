using System.Net.Http;
using FreightDesk.Manager.Mac.Agent;
using FreightDesk.Manager.Service;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace FreightDesk.Manager.Mac.Tests;

public sealed class ShutdownTests
{
    [Fact]
    public async Task The_whole_background_part_starts_and_stops_cleanly()
    {
        var folder = Path.Combine(Path.GetTempPath(), "fdm-shutdown-" + Guid.NewGuid().ToString("N"));
        var port = FreePort();
        try
        {
            var paths = new ManagerPaths(folder);
            paths.EnsureCreated();
            var builder = Host.CreateApplicationBuilder();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["server:port"] = $"{port}", ["scales:autoDetect:serialPassive"] = "false" });
            builder.Services.AddMacManager(builder.Configuration, paths);
            var host = builder.Build();
            await host.StartAsync();
            using (var http = new HttpClient())
            {
                for (var i = 0; ; i++)
                {
                    try { Assert.Contains("version", await http.GetStringAsync($"http://127.0.0.1:{port}/health")); break; }
                    catch (HttpRequestException) when (i < 50) { await Task.Delay(100); }
                }
            }
            await host.StopAsync();
            await ((IAsyncDisposable)host).DisposeAsync(); // must not throw: launchd would log a crash at every logout and update
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static int FreePort()
    {
        using var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        return ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
    }
}
