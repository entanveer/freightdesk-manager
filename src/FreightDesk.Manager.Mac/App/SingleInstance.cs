using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>One window per user. A second start asks the first one to come forward.</summary>
internal static class SingleInstance
{
    private static readonly string Folder = Path.GetDirectoryName(TrayLog.Folder)!;
    private static readonly string ShowFile = Path.Combine(Folder, "show");
    private static FileStream? _lock;
    private static FileSystemWatcher? _watcher;

    public static bool Acquire()
    {
        Directory.CreateDirectory(Folder);
        try
        {
            _lock = new FileStream(Path.Combine(Folder, "window.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            File.Delete(ShowFile);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public static void AskToShow() => File.WriteAllText(ShowFile, "");

    /// <summary>Calls back at once when a second start asks for the window.</summary>
    public static void Listen(Action show)
    {
        _watcher = new FileSystemWatcher(Folder, "show");
        _watcher.Created += (_, _) => { if (ShowRequested()) show(); };
        Task.Run(() => _watcher.EnableRaisingEvents = true); // on a Mac this can wait a long time for the disk
    }

    public static bool ShowRequested()
    {
        if (!File.Exists(ShowFile)) return false;
        try
        {
            File.Delete(ShowFile);
        }
        catch (IOException)
        {
            return false; // still being written; the next look finds it
        }
        return true;
    }
}
