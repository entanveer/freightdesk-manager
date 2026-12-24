namespace FreightDesk.Manager.Service;

/// <summary>On-disk layout (plan §2.6). <c>FDM_DATADIRECTORY</c> overrides the root for development.</summary>
public sealed class ManagerPaths
{
    public ManagerPaths(string? dataRoot = null)
    {
        Root = dataRoot ?? Environment.GetEnvironmentVariable("FDM_DATADIRECTORY") ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FreightDesk", "Manager");
    }

    public string Root { get; }
    public string Config => Path.Combine(Root, "config");
    public string SettingsFile => Path.Combine(Config, "settings.json");
    public string Logs => Path.Combine(Root, "logs");
    public string Spool => Path.Combine(Root, "spool");
    public string Updates => Path.Combine(Root, "updates");
    public string State => Path.Combine(Root, "state");

    public void EnsureCreated()
    {
        foreach (var d in new[] { Config, Logs, Spool, Updates, State })
            Directory.CreateDirectory(d);
    }
}
