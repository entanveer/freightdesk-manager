// Test helper of ui-test.sh: reads a window the way VoiceOver does, and clicks with the real mouse pointer.
// ui <pid> windows | texts | press <name> | menus | menu <menu> <item> | icon | icon-menu | icon-press <item> | menu-bar | on-screen
import AppKit
import ApplicationServices

let args = CommandLine.arguments
let app = AXUIElementCreateApplication(pid_t(args[1])!)
let what = args[2]

func stop(_ message: String) -> Never {
    FileHandle.standardError.write((message + "\n").data(using: .utf8)!)
    exit(1)
}

func get(_ element: AXUIElement, _ attribute: String) -> CFTypeRef? {
    var value: CFTypeRef?
    return AXUIElementCopyAttributeValue(element, attribute as CFString, &value) == .success ? value : nil
}

func text(_ element: AXUIElement, _ attribute: String) -> String {
    guard let value = get(element, attribute) else { return "" }
    return (value as? String) ?? (value as? NSNumber)?.stringValue ?? ""
}

func list(_ element: AXUIElement, _ attribute: String) -> [AXUIElement] {
    (get(element, attribute) as? [AXUIElement]) ?? []
}

func each(_ element: AXUIElement, _ visit: (AXUIElement, String) -> Bool) -> Bool {
    let role = text(element, "AXRole")
    if role == "AXMenuBar" { return false }
    if visit(element, role) { return true }
    for child in list(element, "AXChildren") where each(child, visit) { return true }
    return false
}

func click(_ element: AXUIElement) {
    var point = CGPoint.zero
    var size = CGSize.zero
    guard let p = get(element, "AXPosition"), let s = get(element, "AXSize"),
        AXValueGetValue(p as! AXValue, .cgPoint, &point), AXValueGetValue(s as! AXValue, .cgSize, &size) else { stop("no position") }
    let middle = CGPoint(x: point.x + size.width / 2, y: point.y + size.height / 2)
    for type in [CGEventType.mouseMoved, .leftMouseDown, .leftMouseUp] {
        CGEvent(mouseEventSource: nil, mouseType: type, mouseCursorPosition: middle, mouseButton: .left)?.post(tap: .cghidEventTap)
        usleep(80_000)
    }
    print("clicked at \(Int(middle.x)),\(Int(middle.y))")
}

if !AXIsProcessTrusted() { stop("macOS does not let this program read other windows") }
let windows = list(app, "AXWindows")

switch what {
case "windows":
    print(windows.count)
case "texts":
    for window in windows {
        _ = each(window) { element, role in
            let parts = ["AXTitle", "AXValue", "AXDescription"].map { text(element, $0) }.filter { !$0.isEmpty }
            if role != "AXGroup" { print(([role] + parts).joined(separator: " | ")) }
            return false
        }
    }
case "press":
    AXUIElementSetAttributeValue(app, "AXFrontmost" as CFString, kCFBooleanTrue)
    usleep(300_000)
    let found = windows.contains { window in
        each(window) { element, role in
            guard role == "AXButton" || role == "AXRow", [text(element, "AXTitle"), text(element, "AXDescription")].contains(args[3]) else { return false }
            click(element)
            return true
        }
    }
    if !found { stop("nothing to click named \(args[3])") }
case "menus":
    guard let bar = get(app, "AXMenuBar") else { stop("no menu bar") }
    for item in list(bar as! AXUIElement, "AXChildren") {
        let names = list(item, "AXChildren").flatMap { list($0, "AXChildren") }.map { text($0, "AXTitle") }.filter { !$0.isEmpty }
        print(text(item, "AXTitle") + ": " + names.joined(separator: ", "))
    }
case "menu":
    AXUIElementSetAttributeValue(app, "AXFrontmost" as CFString, kCFBooleanTrue)
    usleep(300_000)
    guard let bar = get(app, "AXMenuBar"), let menu = list(bar as! AXUIElement, "AXChildren").first(where: { text($0, "AXTitle") == args[3] }) else { stop("no menu \(args[3])") }
    click(menu)
    usleep(500_000)
    guard let item = list(menu, "AXChildren").flatMap({ list($0, "AXChildren") }).first(where: { text($0, "AXTitle") == args[4] }) else { stop("no menu item \(args[4])") }
    click(item)
case "icon":
    guard let bar = get(app, "AXExtrasMenuBar"), let icon = list(bar as! AXUIElement, "AXChildren").first else { stop("no menu bar icon") }
    click(icon)
case "icon-menu":
    guard let bar = get(app, "AXExtrasMenuBar"), let icon = list(bar as! AXUIElement, "AXChildren").first else { stop("no menu bar icon") }
    list(icon, "AXChildren").flatMap { list($0, "AXChildren") }.map { text($0, "AXTitle") }.forEach { print($0) }
case "icon-press":
    guard let bar = get(app, "AXExtrasMenuBar"), let icon = list(bar as! AXUIElement, "AXChildren").first else { stop("no menu bar icon") }
    click(icon)
    usleep(700_000)
    guard let item = list(icon, "AXChildren").flatMap({ list($0, "AXChildren") }).first(where: { text($0, "AXTitle") == args[3] }) else { stop("no menu item \(args[3])") }
    click(item)
case "menu-bar": // whose menus are at the top of the screen
    let owner = NSWorkspace.shared.menuBarOwningApplication
    print(owner?.processIdentifier == pid_t(args[1])! ? "ours" : owner?.localizedName ?? "nobody's")
case "on-screen": // the windows macOS draws, also while the app does not answer
    let all = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] ?? []
    print(all.filter { $0[kCGWindowOwnerPID as String] as? Int32 == pid_t(args[1])! && $0[kCGWindowLayer as String] as? Int != 25 }.count)
default:
    stop("unknown: \(what)")
}
