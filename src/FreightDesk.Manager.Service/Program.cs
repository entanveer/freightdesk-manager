using Microsoft.Extensions.Hosting.WindowsServices;
using System.Diagnostics;
using FreightDesk.Manager.Service;
using Serilog;
using Serilog.Events;

// FreightDesk Manager service (plan §2.2, §3.1). Runs as the Windows service "FreightDeskManager"
// (LocalSystem, Session 0); also runs as a console app for development (`dotnet run`).
var paths = new ManagerPaths();
paths.EnsureCreated();

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory, // a service's working directory is System32
});

// Layers, last wins: shipped appsettings.json → ProgramData settings.json → FDM_* (dev only) → command line.
builder.Configuration.AddJsonFile(paths.SettingsFile, optional: true, reloadOnChange: true);
builder.Configuration.AddEnvironmentVariables("FDM_");
builder.Configuration.AddCommandLine(args);

builder.Services.AddWindowsService(o => o.ServiceName = "FreightDeskManager");

var level = Enum.TryParse<LogEventLevel>(builder.Configuration["logging:level"], ignoreCase: true, out var l) ? l : LogEventLevel.Information;
var retainDays = int.TryParse(builder.Configuration["logging:retainDays"], out var d) ? d : 14;
var logConfig = new LoggerConfiguration()
    .MinimumLevel.Is(level)
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Version", FreightDesk.Manager.Protocol.V1Handler.AgentVersion)
    .WriteTo.File(Path.Combine(paths.Logs, "service-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: retainDays,
        fileSizeLimitBytes: 10 * 1024 * 1024,
        rollOnFileSizeLimit: true,
        shared: true, // opened with FileShare.ReadWrite so the tray (and Notepad) can read the live file
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}");
if (!WindowsServiceHelpers.IsWindowsService())
    logConfig.WriteTo.Console(outputTemplate: "{Timestamp:HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}");
if (EventSourceExists("FreightDesk Manager")) // registered by the installer (plan §3.3)
    logConfig.WriteTo.EventLog("FreightDesk Manager", manageEventSource: false, restrictedToMinimumLevel: LogEventLevel.Warning,
        eventIdProvider: new StableEventIdProvider());
Log.Logger = logConfig.CreateLogger();
builder.Services.AddSerilog();

builder.Services.AddManager(builder.Configuration, paths);

try
{
    Log.Information("FreightDesk Manager {Version} starting (data {Root})", FreightDesk.Manager.Protocol.V1Handler.AgentVersion, paths.Root);
    var aclFixed = LogAcl.Repair(paths.Logs);
    if (aclFixed > 0) Log.Information("Made {Count} log file(s) readable by Users", aclFixed);
    await builder.Build().RunAsync();
    return 0;
}
catch (Exception ex)
{
    Log.Fatal(ex, "FreightDesk Manager terminated");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

static bool EventSourceExists(string source)
{
    try
    {
        return EventLog.SourceExists(source);
    }
    catch (Exception ex) when (ex is System.Security.SecurityException or InvalidOperationException or UnauthorizedAccessException)
    {
        return false;
    }
}
