using FreightDesk.Manager.Core.Printing;
using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FreightDesk.Manager.IntegrationTests;

public sealed class ShutdownTests
{
    /// <summary>The queue and the scale manager are registered under two names, so the container disposes each twice.</summary>
    [Fact]
    public async Task The_production_services_are_disposed_cleanly()
    {
        var folder = Path.Combine(Path.GetTempPath(), "fdm-shutdown-" + Guid.NewGuid().ToString("N"));
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddManager(builder.Configuration, new ManagerPaths(folder));
        var host = builder.Build();
        Assert.NotNull(host.Services.GetRequiredService<IPrintService>());
        Assert.NotNull(host.Services.GetRequiredService<IScaleService>());
        await ((IAsyncDisposable)host).DisposeAsync();
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }
}
