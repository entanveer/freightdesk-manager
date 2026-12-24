using FreightDesk.Manager.Core.Printing;
using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Mac.Printing;
using FreightDesk.Manager.Mac.Scales;
using FreightDesk.Manager.Printing;
using FreightDesk.Manager.Protocol;
using FreightDesk.Manager.Scales;
using FreightDesk.Manager.Scales.Io;
using FreightDesk.Manager.Service;
using Microsoft.Extensions.FileProviders;
using Serilog;
using Serilog.Events;

namespace FreightDesk.Manager.Mac.Agent;

/// <summary>
/// The background part (<c>--agent</c>): the Mac counterpart of the Windows service. launchd starts it at login as the
/// signed-in user and restarts it if it stops, so printing goes on when the window and menu bar icon are closed.
/// </summary>
internal static class AgentHost
{
    public static string DataRoot { get; } = Environment.GetEnvironmentVariable("FDM_DATADIRECTORY") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FreightDesk", "Agent");

    public static string PortsFile { get; } = Path.Combine(new ManagerPaths(DataRoot).State, "scale-ports.json");

    public static async Task<int> RunAsync(string[] args)
    {
        var paths = new ManagerPaths(DataRoot);
        paths.EnsureCreated();

        // No file watchers: starting one on a Mac first writes out everything the whole disk has pending, which took 25 seconds
        // right after an install. The settings are looked at every few seconds instead.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory, Args = ["--hostBuilder:reloadConfigOnChange=false"] });
        var settings = new PhysicalFileProvider(paths.Config) { UsePollingFileWatcher = true, UseActivePolling = true };
        // Last wins: the defaults shared with Windows, the user's settings.json, FDM_* (development), the command line.
        builder.Configuration.AddJsonStream(typeof(AgentHost).Assembly.GetManifestResourceStream("appsettings.json")!);
        builder.Configuration.AddJsonFile(settings, Path.GetFileName(paths.SettingsFile), optional: true, reloadOnChange: true);
        builder.Configuration.AddEnvironmentVariables("FDM_");
        builder.Configuration.AddCommandLine(args.Where(a => a.Contains('=', StringComparison.Ordinal)).ToArray());

        var level = Enum.TryParse<LogEventLevel>(builder.Configuration["logging:level"], ignoreCase: true, out var l) ? l : LogEventLevel.Information;
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(level)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .WriteTo.File(Path.Combine(paths.Logs, "service-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: int.TryParse(builder.Configuration["logging:retainDays"], out var d) ? d : 14,
                fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}",
                formatProvider: System.Globalization.CultureInfo.InvariantCulture)
            .CreateLogger();
        builder.Services.AddSerilog();
        builder.Services.AddMacManager(builder.Configuration, paths);

        try
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            Log.Information("FreightDesk Manager {Version} starting on {Os} ({Arch}), {Ms:F0} ms after launch", V1Handler.AgentVersion, Environment.OSVersion.VersionString,
                System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture, (DateTime.Now - me.StartTime).TotalMilliseconds);
            await builder.Build().RunAsync().ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "FreightDesk Manager terminated");
            return 1;
        }
        finally
        {
            await Log.CloseAndFlushAsync().ConfigureAwait(false);
        }
    }

    internal static void AddMacManager(this IServiceCollection services, IConfiguration config, ManagerPaths paths)
    {
        services.AddSingleton(paths);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ICommand, SystemCommand>();
        services.Configure<ServerOptions>(config.GetSection(ServerOptions.Section));
        services.Configure<DownloadOptions>(config.GetSection(DownloadOptions.Section));
        services.Configure<PrintingOptions>(config.GetSection(PrintingOptions.Section));
        services.PostConfigure<PrintingOptions>(o => o.SpoolDirectory ??= paths.Spool);
        services.Configure<ScalesOptions>(config.GetSection(ScalesOptions.Section));

        services.AddSingleton<CupsCatalog>();
        services.AddSingleton<IPrinterCatalog>(sp => sp.GetRequiredService<CupsCatalog>());
        services.AddSingleton<IPrinterResolver>(sp => sp.GetRequiredService<CupsCatalog>());
        services.AddSingleton<IPdfPrinter, CupsPdfPrinter>();
        services.AddLabelDownloader();
        services.AddSingleton<PrintQueue>();
        services.AddSingleton<IPrintService>(sp => sp.GetRequiredService<PrintQueue>());

        services.AddSingleton(_ => new PortRegistry(PortsFile));
        services.AddSingleton<IPortInventory, MacPortInventory>();
        services.AddSingleton<ISerialPortFactory, MacSerialPortFactory>();
        services.AddSingleton<ScaleManager>();
        services.AddSingleton<IScaleService>(sp => sp.GetRequiredService<ScaleManager>());
        services.AddHostedService<ScaleManagerHost>();

        services.AddProtocol();
    }
}
