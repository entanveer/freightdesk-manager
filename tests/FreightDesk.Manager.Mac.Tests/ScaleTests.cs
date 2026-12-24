using FreightDesk.Manager.Core;
using FreightDesk.Manager.Mac.App;
using FreightDesk.Manager.Mac.Scales;
using FreightDesk.Manager.Scales;
using FreightDesk.Manager.Scales.Io;
using FreightDesk.Manager.Service;
using FreightDesk.Manager.Tray;
using Xunit;

namespace FreightDesk.Manager.Mac.Tests;

public sealed class ScaleTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fdm-mac-").FullName;
    private string PortsFile => Path.Combine(_folder, "ports.json");
    public void Dispose() => Directory.Delete(_folder, true);

    private static SerialDevice Usb(string path, string? serial = null, string product = "6001") => new(path, "0403", product, serial, "FT232R USB UART");
    private static string[] Coms(PortRegistry r, params SerialDevice[] d) => r.Assign(d).Select(a => a.Com).ToArray();

    [Fact]
    public void A_scale_keeps_its_number_in_another_socket_and_after_a_restart()
    {
        var a = Usb("/dev/cu.usbserial-1", "A1");
        var b = Usb("/dev/cu.usbserial-2", "B2");
        Assert.Equal(["COM3", "COM4"], Coms(new PortRegistry(PortsFile), a, b));

        var restarted = new PortRegistry(PortsFile);
        Assert.Equal(["COM4"], Coms(restarted, b with { Path = "/dev/cu.usbserial-9" }));
        Assert.Equal("/dev/cu.usbserial-9", restarted.PathOf("COM4"));
        Assert.Equal(["COM5", "COM3"], Coms(restarted, Usb("/dev/cu.new", "C3"), a));
        Assert.Null(restarted.PathOf("COM99"));
    }

    [Fact]
    public void Two_identical_scales_without_serial_numbers_are_told_apart_by_socket()
    {
        var left = Usb("/dev/cu.usbserial-110");
        var right = Usb("/dev/cu.usbserial-120");
        var r = new PortRegistry(PortsFile);
        Assert.Equal(["COM3", "COM4"], Coms(r, left, right));
        Assert.Equal(["COM4", "COM3"], Coms(r, right, left));
        Assert.Equal(["COM4"], Coms(r, right));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[null,{\"Com\":null}]")]
    [InlineData("[]")]
    public void A_damaged_file_does_not_stop_scales(string content)
    {
        File.WriteAllText(PortsFile, content);
        Assert.Equal(["COM3"], Coms(new PortRegistry(PortsFile), Usb("/dev/cu.usbserial-1")));
    }

    [Theory]
    [InlineData("/dev/cu.usbserial-A10K", true)]
    [InlineData("/dev/cu.usbmodem14201", true)]
    [InlineData("/dev/cu.PL2303G-USBtoUART110", true)]
    [InlineData("/dev/cu.Bluetooth-Incoming-Port", false)]
    [InlineData("/dev/cu.debug-console", false)]
    [InlineData("/dev/cu.wlan-debug", false)]
    public void Only_usb_serial_devices_are_opened(string path, bool expected) => Assert.Equal(expected, MacPortInventory.IsCandidate(path));

    [Fact]
    public void Device_names_come_from_the_usb_device_even_behind_a_hub()
    {
        const string plist = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><array>
              <dict><key>idVendor</key><integer>1452</integer><key>idProduct</key><integer>1</integer><key>USB Product Name</key><string>Hub</string>
                <key>IORegistryEntryChildren</key><array>
                  <dict><key>idVendor</key><integer>1027</integer><key>idProduct</key><integer>24577</integer><key>USB Product Name</key><string>FT232R USB UART</string><key>USB Serial Number</key><string>A10K</string>
                    <key>IORegistryEntryChildren</key><array><dict><key>IOClass</key><string>AppleUSBFTDI</string><key>IORegistryEntryChildren</key><array>
                      <dict><key>IOCalloutDevice</key><string>/dev/cu.usbserial-A10K</string><key>IODialinDevice</key><string>/dev/tty.usbserial-A10K</string></dict>
                    </array></dict></array></dict>
                </array></dict>
            </array></plist>
            """;
        Assert.Equal([new SerialDevice("/dev/cu.usbserial-A10K", "0403", "6001", "A10K", "FT232R USB UART")], IoRegistry.Parse(plist));
        Assert.Empty(IoRegistry.Parse(""));
    }

    [Fact]
    public void Opening_an_unplugged_or_unknown_port_says_not_found()
    {
        var r = new PortRegistry(PortsFile);
        r.Assign([Usb(Path.Combine(_folder, "gone"))]);
        var factory = new MacSerialPortFactory(r);
        Assert.Throws<ScalePortNotFoundException>(() => factory.Open("COM3", SerialLineSettings.Default9600_8N1, false, false));
        Assert.Throws<ScalePortNotFoundException>(() => factory.Open("COM8", SerialLineSettings.Default9600_8N1, false, false));
    }

    [Theory]
    [InlineData("gui/501/online.freightdesk.manager.agent = {\n\tactive count = 1\n\tstate = running\n\tspawn type = x\n\t\tstate = active\n}", ServiceState.Running)]
    [InlineData("x = {\n\tstate = not running\n\t\tstate = running\n}", ServiceState.Stopped)]
    [InlineData("", ServiceState.Unknown)]
    [InlineData("\tstate = spawn scheduled\n", ServiceState.Starting)]
    [InlineData("\tstate = xpcproxy\n", ServiceState.Starting)]
    internal void Launchd_state_is_read(string text, ServiceState expected) => Assert.Equal(expected, LaunchAgent.ParseState(text));

    [Fact]
    public void Port_owner_is_read_from_lsof()
    {
        Assert.Equal((812, "freightdesk_printing"), TcpOwner.Parse("p812\ncfreightdesk_printing\nf7\n"));
        Assert.Null(TcpOwner.Parse(""));
    }

    [Fact]
    public void Updates_ask_for_the_mac_package()
    {
        using var updates = new UpdateChecker();
        Assert.Contains("os=mac", updates.CheckUrl("2.0.5").Query, StringComparison.Ordinal);
        Assert.Contains("os=mac", UpdateChecker.DefaultDownloadUrl.Query, StringComparison.Ordinal);
    }
}
