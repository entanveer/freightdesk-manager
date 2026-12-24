using Avalonia.Controls;
using Avalonia.Platform;

namespace FreightDesk.Manager.Mac.Native;

/// <summary>Dock icon, window style and alerts. Does nothing on other systems, so the window can be drawn on a developer PC.</summary>
internal static class Desktop
{
    private static nint App => ObjC.Send(ObjC.Class("NSApplication"), "sharedApplication");

    /// <summary>The Dock icon and the menus at the top of the screen are there only while the window is open.</summary>
    public static void ShowInDock(bool show)
    {
        if (OperatingSystem.IsMacOS()) ObjC.Send(App, "setActivationPolicy:", show ? 0 : 1); // regular : accessory
    }

    /// <summary>
    /// macOS brings an app it opens to the front before the app gets its menus, and then goes on showing the menus of the app
    /// before it. Only a real change of the app in front helps, so the Dock takes over until the next <see cref="BringToFront"/>.
    /// </summary>
    public static void StepBack()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var docks = ObjC.Send(ObjC.Class("NSRunningApplication"), "runningApplicationsWithBundleIdentifier:", ObjC.Text("com.apple.dock"));
        var dock = ObjC.Send(docks, "firstObject");
        if (dock != 0) ObjC.Send(dock, "activateWithOptions:", 0);
    }

    public static void BringToFront()
    {
        if (OperatingSystem.IsMacOS()) ObjC.Send(App, "activateIgnoringOtherApps:", 1);
    }

    /// <summary>System Settings, Accessibility, Reduce motion.</summary>
    public static bool ReduceMotion =>
        OperatingSystem.IsMacOS() && ObjC.Ask(ObjC.Send(ObjC.Class("NSWorkspace"), "sharedWorkspace"), "accessibilityDisplayShouldReduceMotion");

    private static nint Native(Window w) => w.TryGetPlatformHandle() is IMacOSTopLevelPlatformHandle h ? h.NSWindow : 0;

    /// <summary>A tall title bar with centred window buttons, and the system's sidebar material behind the window.</summary>
    public static void StyleWindow(Window w)
    {
        if (!OperatingSystem.IsMacOS() || Native(w) is not (not 0 and var window)) return;
        var toolbar = ObjC.Send(ObjC.Send(ObjC.Class("NSToolbar"), "alloc"), "initWithIdentifier:", ObjC.Text("main"));
        ObjC.Send(toolbar, "setShowsBaselineSeparator:", 0);
        ObjC.Send(window, "setToolbar:", toolbar);
        ObjC.Send(window, "setToolbarStyle:", 3); // unified
        ObjC.Send(window, "setTitlebarSeparatorStyle:", 1); // none

        var effect = ObjC.Class("NSVisualEffectView");
        var views = ObjC.Send(ObjC.Send(window, "contentView"), "subviews");
        for (nint i = 0, n = ObjC.Send(views, "count"); i < n; i++)
        {
            var view = ObjC.Send(views, "objectAtIndex:", i);
            if ((ObjC.Send(view, "isKindOfClass:", effect) & 0xff) == 0 || ObjC.Send(view, "blendingMode") != 0) continue; // 0: behind the window
            ObjC.Send(view, "setMaterial:", 7); // sidebar
            ObjC.Send(view, "setState:", 0); // paler while another app is in front
        }
    }

    public static long WindowNumber(Window w) => OperatingSystem.IsMacOS() ? ObjC.Send(Native(w), "windowNumber") : 0;

    private static volatile bool _alertsReady;

    /// <summary>
    /// The first alert waits until macOS's icon service answers. When that service is stuck, the window would not answer for minutes,
    /// so the wait happens here in the background, and until it is over messages use a plain window.
    /// </summary>
    public static bool AlertsReady => _alertsReady;

    public static void PrepareAlerts()
    {
        if (!OperatingSystem.IsMacOS()) return;
        Task.Run(() =>
        {
            var pool = ObjC.New("NSAutoreleasePool");
            ObjC.Send(ObjC.Send(ObjC.Class("NSWorkspace"), "sharedWorkspace"), "iconForFile:", ObjC.Text(Environment.ProcessPath ?? "/"));
            ObjC.Send(pool, "drain");
            _alertsReady = true;
        });
    }

    /// <summary>Our own copy of the icon for alerts.</summary>
    private static readonly Lazy<nint> Icon = new(() =>
    {
        using var stream = typeof(Desktop).Assembly.GetManifestResourceStream("icon.png")!;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        unsafe
        {
            fixed (byte* start = bytes)
                return ObjC.Send(ObjC.Send(ObjC.Class("NSImage"), "alloc"), "initWithData:", ObjC.Send(ObjC.Class("NSData"), "dataWithBytes:length:", (nint)start, bytes.Length));
        }
    });

    /// <summary>A standard Mac alert. Returns the index of the chosen button; the first one is the default.</summary>
    public static int Alert(string heading, string text, bool warning, params string[] buttons)
    {
        var alert = ObjC.New("NSAlert");
        ObjC.Send(alert, "setMessageText:", ObjC.Text(heading));
        ObjC.Send(alert, "setInformativeText:", ObjC.Text(text));
        ObjC.Send(alert, "setAlertStyle:", warning ? 0 : 1);
        ObjC.Send(alert, "setIcon:", Icon.Value);
        foreach (var b in buttons) ObjC.Send(alert, "addButtonWithTitle:", ObjC.Text(b));
        BringToFront();
        var answer = ObjC.Send(alert, "runModal");
        ObjC.Send(alert, "release");
        return (int)answer - 1000; // NSAlertFirstButtonReturn
    }
}
