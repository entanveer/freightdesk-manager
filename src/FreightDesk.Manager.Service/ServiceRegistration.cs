using FreightDesk.Manager.Core.Printing;
using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Printing;
using FreightDesk.Manager.Protocol;
using FreightDesk.Manager.Scales;
using FreightDesk.Manager.Scales.Io;
using Microsoft.Extensions.Options;

namespace FreightDesk.Manager.Service;

internal static class ServiceRegistration
{
    /// <summary>Production wiring: printing, scales, protocol and the WebSocket server.</summary>
    public static IServiceCollection AddManager(this IServiceCollection services, IConfiguration config, ManagerPaths paths)
    {
        services.AddSingleton(paths);
        services.AddSingleton(TimeProvider.System);
        services.Configure<ServerOptions>(config.GetSection(ServerOptions.Section));
        services.Configure<DownloadOptions>(config.GetSection(DownloadOptions.Section));
        services.Configure<PrintingOptions>(config.GetSection(PrintingOptions.Section));
        services.PostConfigure<PrintingOptions>(o => o.SpoolDirectory ??= paths.Spool);
        services.Configure<ScalesOptions>(config.GetSection(ScalesOptions.Section));

        // Printing
        services.AddSingleton<WinSpoolPrinterCatalog>();
        services.AddSingleton<IPrinterCatalog>(sp => sp.GetRequiredService<WinSpoolPrinterCatalog>());
        services.AddSingleton<IPrinterResolver>(sp => new CatalogResolver(sp.GetRequiredService<WinSpoolPrinterCatalog>()));
        services.AddSingleton<IPdfPrinter, GdiPdfPrinter>();
        services.AddSingleton<IUserSessionPrintHandoff, TrayPipeHandoff>();
        services.AddLabelDownloader();
        services.AddSingleton<PrintQueue>();
        services.AddSingleton<IPrintService>(sp => sp.GetRequiredService<PrintQueue>());

        // Scales (serial/COM only in v1, D4â€²)
        services.AddSingleton<IPortInventory, WmiPortInventory>();
        services.AddSingleton<ISerialPortFactory, SystemSerialPortFactory>();
        services.AddSingleton<ScaleManager>();
        services.AddSingleton<IScaleService>(sp => sp.GetRequiredService<ScaleManager>());
        services.AddHostedService<ScaleManagerHost>();

        services.AddProtocol();
        return services;
    }
}
