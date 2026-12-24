using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using FreightDesk.Manager.Core;
using FreightDesk.Manager.Scales.Io;

namespace FreightDesk.Manager.Mac.Scales;

/// <summary>USB serial devices, named from the I/O registry and numbered by <see cref="PortRegistry"/>.</summary>
internal sealed class MacPortInventory(ICommand command, PortRegistry registry, ILogger<MacPortInventory> logger) : IPortInventory
{
    /// <summary>A path the automatic Mac test uses to stand in for a scale.</summary>
    private static readonly string? TestDevice = Environment.GetEnvironmentVariable("FDM_TEST_SCALE_DEVICE");

    private string _seen = "";
    private IReadOnlyList<SerialDevice> _devices = [];

    public IReadOnlyList<PortInfo> GetPorts()
    {
        // cu.*, not tty.*: opening tty.* waits for a carrier signal that most scales never raise.
        var paths = Directory.Exists("/dev") ? Directory.GetFiles("/dev", "cu.*").Order(StringComparer.Ordinal).ToList() : [];
        var seen = string.Join('\n', paths);
        if (seen != _seen)
        {
            _devices = Describe(paths);
            _seen = seen;
        }
        IReadOnlyList<SerialDevice> devices = TestDevice is { Length: > 0 } && File.Exists(TestDevice)
            ? [.. _devices, new SerialDevice(TestDevice, null, null, null, "Test scale")] : _devices;
        return registry.Assign(devices)
            .OrderBy(a => int.Parse(a.Com.AsSpan(3), CultureInfo.InvariantCulture))
            .Select(a => new PortInfo(a.Com, $"{a.Device.Name ?? "USB serial device"} ({a.Com})", null)).ToList();
    }

    private IReadOnlyList<SerialDevice> Describe(IReadOnlyList<string> paths)
    {
        IReadOnlyList<SerialDevice> usb = [];
        if (paths.Any(IsCandidate))
        {
            try
            {
                usb = IoRegistry.Parse(command.Run("/usr/sbin/ioreg", ["-a", "-l", "-r", "-c", "IOUSBHostDevice"]));
            }
            catch (Exception ex) when (ex is IOException or XmlException)
            {
                logger.LogInformation("USB device names are not available: {Message}", ex.Message);
            }
        }
        return paths.Where(IsCandidate).Select(p => usb.FirstOrDefault(d => d.Path == p) ?? new SerialDevice(p, null, null, null, null)).ToList();
    }

    /// <summary>USB adapters only: never Bluetooth or the Mac's own debug ports.</summary>
    internal static bool IsCandidate(string path)
    {
        bool Has(string s) => path.Contains(s, StringComparison.OrdinalIgnoreCase);
        return !Has("bluetooth") && !Has("debug") && !Has("wlan") && (Has("usb") || Has("serial") || Has("uart"));
    }
}

/// <summary>Reads <c>ioreg -a</c>: finds each serial port and the USB device it belongs to.</summary>
internal static class IoRegistry
{
    public static IReadOnlyList<SerialDevice> Parse(string plist)
    {
        if (string.IsNullOrWhiteSpace(plist)) return []; // no USB device
        using var reader = XmlReader.Create(new StringReader(plist), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, CheckCharacters = false });
        var found = new List<SerialDevice>();
        foreach (var dict in XDocument.Load(reader).Root!.Descendants("dict").Where(d => d.Parent!.Name == "array" && d.Parent.Parent!.Name == "plist"))
            Walk(dict, null, found);
        return found.DistinctBy(d => d.Path).ToList();
    }

    private static void Walk(XElement dict, SerialDevice? usb, List<SerialDevice> found)
    {
        var values = new Dictionary<string, XElement>();
        foreach (var key in dict.Elements("key"))
            if (key.ElementsAfterSelf().FirstOrDefault() is { } value) values.TryAdd(key.Value, value);

        string? Text(string name) => values.TryGetValue(name, out var v) && v.Name == "string" && v.Value.Trim().Length > 0 ? v.Value.Trim() : null;
        string? Hex(string name) => values.TryGetValue(name, out var v) && int.TryParse(v.Value, CultureInfo.InvariantCulture, out var n) ? n.ToString("x4", CultureInfo.InvariantCulture) : null;

        if (Hex("idVendor") is { } vendor)
            usb = new SerialDevice("", vendor, Hex("idProduct"), Text("USB Serial Number") ?? Text("kUSBSerialNumberString"), Text("USB Product Name") ?? Text("kUSBProductString"));
        if (Text("IOCalloutDevice") is { } path)
            found.Add(usb is null ? new SerialDevice(path, null, null, null, null) : usb with { Path = path });
        if (values.TryGetValue("IORegistryEntryChildren", out var children))
            foreach (var child in children.Elements("dict")) Walk(child, usb, found);
    }
}

/// <summary>Opens the device behind a COM number.</summary>
internal sealed class MacSerialPortFactory(PortRegistry registry) : ISerialPortFactory
{
    private readonly SystemSerialPortFactory _system = new();

    public ISerialConnection Open(string port, SerialLineSettings line, bool dtr, bool rts)
    {
        var path = registry.PathOf(port);
        if (path is null || !File.Exists(path)) throw new ScalePortNotFoundException(port);
        try
        {
            return _system.Open(path, line, dtr, rts);
        }
        catch (PlatformNotSupportedException ex) // mark/space parity and 1.5 stop bits do not exist on the Mac
        {
            throw new ScalePortNotFoundException(port, ex);
        }
    }
}
