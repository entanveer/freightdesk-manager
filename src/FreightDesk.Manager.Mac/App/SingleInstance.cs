using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.App;

/// <summary>One window per user. A second start asks the first one to come forward.</summary>
internal static class SingleInstance
{
    private static readonly string Folder = Path.GetDirectoryName(TrayLog.Folder)!;
    private static readonly string ShowFile = Path.Combine(Folder, "show");
    private static FileStream? _lock;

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

    public static bool ShowRequested()
    {
        if (!File.Exists(ShowFile)) return false;
        File.Delete(ShowFile);
        return true;
    }
}
