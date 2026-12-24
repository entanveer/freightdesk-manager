using System.Runtime.InteropServices;
using FreightDesk.Manager.Tray;

namespace FreightDesk.Manager.Mac.Native;

/// <summary>Messages in Notification Center: the Mac counterpart of the balloons of the Windows tray icon.</summary>
internal static unsafe class Notifications
{
    private static nint _center;

    /// <summary>Raised with the id of the notification the user clicked, on a system thread.</summary>
    public static event Action<string>? Clicked;

    /// <summary>macOS asks the user for permission the first time.</summary>
    public static void Start()
    {
        if (!OperatingSystem.IsMacOS() || _center != 0) return;
        // Without an app bundle macOS ends the program instead of returning an error.
        if (ObjC.Send(ObjC.Send(ObjC.Class("NSBundle"), "mainBundle"), "bundleIdentifier") == 0) return;
        NativeLibrary.Load("/System/Library/Frameworks/UserNotifications.framework/UserNotifications");
        _center = ObjC.Send(ObjC.Class("UNUserNotificationCenter"), "currentNotificationCenter");
        ObjC.Send(_center, "setDelegate:", ObjC.NewObject("FreightDeskNotificationDelegate",
            ("userNotificationCenter:willPresentNotification:withCompletionHandler:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&WillPresent, "v@:@@@?"),
            ("userNotificationCenter:didReceiveNotificationResponse:withCompletionHandler:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DidReceive, "v@:@@@?")));
        ObjC.Send(_center, "requestAuthorizationWithOptions:completionHandler:", 2 | 4, ObjC.NewBlock((nint)(delegate* unmanaged<nint, byte, nint, void>)&Answered)); // sound, alert
    }

    /// <summary>A new notification with the same id replaces the old one.</summary>
    public static void Show(string id, string title, string text)
    {
        TrayLog.Info($"Notification: {title}");
        if (_center == 0) return;
        var content = ObjC.New("UNMutableNotificationContent");
        ObjC.Send(content, "setTitle:", ObjC.Text(title));
        ObjC.Send(content, "setBody:", ObjC.Text(text));
        var request = ObjC.Send(ObjC.Class("UNNotificationRequest"), "requestWithIdentifier:content:trigger:", ObjC.Text(id), content, 0);
        ObjC.Send(_center, "addNotificationRequest:withCompletionHandler:", request, 0);
        ObjC.Send(content, "release");
    }

    [UnmanagedCallersOnly]
    private static void Answered(nint block, byte allowed, nint error) =>
        TrayLog.Info(allowed != 0 ? "Notifications are allowed" : "Notifications are off" + (error == 0 ? "" : ": " + ObjC.Text(ObjC.Send(error, "localizedDescription"))));

    /// <summary>Shows it as a banner even while the window is in front.</summary>
    [UnmanagedCallersOnly]
    private static void WillPresent(nint self, nint selector, nint center, nint notification, nint done) => ObjC.Call(done, 8 | 16); // list, banner

    [UnmanagedCallersOnly]
    private static void DidReceive(nint self, nint selector, nint center, nint response, nint done)
    {
        try
        {
            var request = ObjC.Send(ObjC.Send(response, "notification"), "request");
            Clicked?.Invoke(ObjC.Text(ObjC.Send(request, "identifier")));
        }
        catch (Exception ex)
        {
            TrayLog.Error("Notification click failed", ex);
        }
        ObjC.Call(done);
    }
}
