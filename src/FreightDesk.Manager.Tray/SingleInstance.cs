using System.Runtime.InteropServices;
using System.Security.Principal;

namespace FreightDesk.Manager.Tray;

/// <summary>
/// One tray per user session (plan §7 item 3): a <c>Local\</c> (per-session) mutex, plus an auto-reset
/// event that a second launch sets to bring the first instance's window forward.
/// </summary>
internal sealed partial class SingleInstance : IDisposable
{
    private const int ASFW_ANY = -1;

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private RegisteredWaitHandle? _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle show, bool isFirst)
    {
        _mutex = mutex;
        _show = show;
        IsFirst = isFirst;
    }

    public bool IsFirst { get; }

    public static SingleInstance Acquire()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var name = @"Local\FreightDesk.Manager.Tray." + identity.User?.Value;
        // Event first, so it exists before any second instance can see the mutex.
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show");
        var mutex = new Mutex(initiallyOwned: true, name, out var created);
        return new SingleInstance(mutex, show, created);
    }

    /// <summary>Second instance: lets the first one take the foreground and asks it to show its window.</summary>
    public void SignalFirst()
    {
        AllowSetForegroundWindow(ASFW_ANY);
        _show.Set();
    }

    /// <summary>First instance: <paramref name="onShow"/> runs on a pool thread for each later launch.</summary>
    public void Listen(Action onShow) =>
        _wait = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);

    public void Dispose()
    {
        _wait?.Unregister(null);
        if (IsFirst)
        {
            try { _mutex.ReleaseMutex(); }
            catch (ApplicationException) { } // not owned by this thread any more
        }
        _mutex.Dispose();
        _show.Dispose();
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
