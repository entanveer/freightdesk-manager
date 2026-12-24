using FreightDesk.Manager.Core;
using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Core.V0;
using FreightDesk.Manager.Scales.Io;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static FreightDesk.Manager.Scales.Tests.Frames;

namespace FreightDesk.Manager.Scales.Tests;

/// <summary>PR 2335 contract behaviour of the agent (plan §4.6), against fake ports and a fake clock.</summary>
public sealed class ScaleManagerTests : IAsyncDisposable
{
    private static readonly SerialLineSettings Line8N1 = SerialLineSettings.Default9600_8N1;

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-10-16T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly FakeSerialFactory _factory = new();
    private readonly FakeInventory _inventory = new();
    private readonly ScalesOptions _options = new() { AutoDetect = { SerialPassive = false } };
    private readonly ScaleManager _manager;

    public ScaleManagerTests()
    {
        _inventory.Ports.Add(new PortInfo("COM5", "USB Serial Port (COM5)", @"FTDIBUS\VID_0403+PID_6001"));
        _manager = new ScaleManager(new StaticOptions<ScalesOptions>(_options), _factory, _inventory, _time, NullLoggerFactory.Instance);
        _manager.RefreshInventory();
    }

    public ValueTask DisposeAsync() => _manager.DisposeAsync();

    private ReadWeightResult Read(string port = "COM5", SerialLineSettings? line = null) => _manager.ReadWeight(port, line ?? Line8N1);

    private FakeConnection OpenAndFeedContinuous(string wireFrame)
    {
        Assert.Equal(ScaleErrorCodes.Connecting, Read().Error);
        Wait.Until(() => _factory.Opened.Any(c => c.Port == "COM5"));
        var conn = _factory.Last("COM5");
        conn.Feed(wireFrame);
        Wait.Until(() => Read().Reading is not null);
        return conn;
    }

    [Fact]
    public async Task Stopping_twice_is_harmless()
    {
        // The host stops the manager, then the service container disposes it again.
        await _manager.StartAsync(CancellationToken.None);
        await _manager.DisposeAsync();
        await _manager.DisposeAsync();
    }

    [Fact]
    public void First_request_opens_the_port_and_later_requests_are_answered_from_cache()
    {
        OpenAndFeedContinuous(StatusWord(1250, decimals: 2, suppressZeros: true));
        var r = Read();
        Assert.Null(r.Error);
        Assert.Equal(12.50m, r.Reading!.Value);
        Assert.True(r.Reading.Stable);
        Assert.Single(_factory.Opened); // one reader per device, not per request

        var reply = V0Replies.ReadWeight(r.Reading, r.Port);
        Assert.Equal("{'command': 'read_weight', 'data': {'weight': '12.50', 'unit': 'lb', 'stable': 'true', 'status': 'stable', 'port': 'COM5'}}", reply);
    }

    [Fact]
    public void Stale_reading_is_a_timeout()
    {
        OpenAndFeedContinuous(StatusWord(1250));
        _time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(ScaleErrorCodes.Timeout, Read().Error);
    }

    [Fact]
    public void Different_line_settings_while_open_conflict()
    {
        OpenAndFeedContinuous(StatusWord(1250));
        Assert.Equal(ScaleErrorCodes.SettingsConflict, Read(line: new SerialLineSettings(2400, 7, SerialParity.Even, SerialStopBits.One)).Error);
    }

    [Fact]
    public void Tray_confirmed_settings_win_over_the_frame()
    {
        _options.Serial.Add(new SerialScaleConfig { Port = "COM5", Baud = 2400, DataBits = 7, Parity = "Even", Protocol = ScaleProtocols.Fairbanks });
        Read();
        Wait.Until(() => _factory.Opened.Any());
        Assert.Equal("2400 7E1", _factory.Last("COM5").Line.ToString());
        Assert.NotEqual(ScaleErrorCodes.SettingsConflict, Read(line: Line8N1).Error);
    }

    [Theory]
    [InlineData("COM9")]
    [InlineData("HID-0922-8003-0123ABC")] // v1 never opens HID (D4′)
    [InlineData("")]
    public void Absent_ports_and_hid_ids_are_not_found(string port) =>
        Assert.Equal(ScaleErrorCodes.NotFound, Read(port).Error);

    [Fact]
    public void Port_names_are_normalised()
    {
        OpenAndFeedContinuous(StatusWord(1250));
        Assert.NotNull(_manager.ReadWeight(@"\\.\com5", Line8N1).Reading);
    }

    [Fact]
    public void Port_held_by_another_program_is_busy_with_backoff()
    {
        _factory.Busy["COM5"] = "";
        Assert.Equal(ScaleErrorCodes.Connecting, Read().Error);
        Wait.Until(() => Read().Error == ScaleErrorCodes.Busy);
        Assert.Equal(ScaleErrorCodes.Busy, Read().Error); // still in backoff, no re-open
        Assert.Empty(_factory.Opened);
    }

    [Fact]
    public void Bluetooth_and_modem_ports_are_never_opened()
    {
        _inventory.Ports.Add(new PortInfo("COM8", "Standard Serial over Bluetooth link (COM8)", @"BTHENUM\{0000}"));
        _manager.RefreshInventory();
        Assert.Equal(ScaleErrorCodes.NotFound, Read("COM8").Error);
        Assert.Empty(_factory.Opened);
    }

    [Fact]
    public void Unplugged_scale_reports_disconnected()
    {
        var conn = OpenAndFeedContinuous(StatusWord(1250));
        conn.Unplug();
        Wait.Until(() => Read().Error == ScaleErrorCodes.Disconnected);
    }

    [Fact]
    public async Task Port_is_closed_after_idle_period()
    {
        var conn = OpenAndFeedContinuous(StatusWord(1250));
        _time.Advance(TimeSpan.FromSeconds(31));
        await _manager.SweepIdleAsync();
        Wait.Until(() => conn.Disposed);
    }

    [Fact]
    public void Auto_mode_polls_with_W_only_when_nothing_streams_and_only_while_there_is_demand()
    {
        Read();
        Wait.Until(() => _factory.Opened.Any());
        var conn = _factory.Last("COM5");

        for (var i = 0; i < 8; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(250));
            Read(); // page polls every 150 ms
            Thread.Sleep(20);
        }
        Wait.Until(() => !conn.Written.IsEmpty);
        Assert.All(conn.Written, w => Assert.Equal(ScaleProtocols.PollW, w));

        conn.Feed("\n 1G      12.50lb \r");
        Wait.Until(() => Read().Reading is not null);
        Assert.Equal(12.50m, Read().Reading!.Value);

        // No requests for longer than the demand window: polling stops.
        var before = conn.Written.Count;
        for (var i = 0; i < 12; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(250));
            Thread.Sleep(10);
        }
        Thread.Sleep(50);
        Assert.InRange(conn.Written.Count - before, 0, 9); // stops within the 2 s window
        var settled = conn.Written.Count;
        _time.Advance(TimeSpan.FromSeconds(1));
        Thread.Sleep(50);
        Assert.Equal(settled, conn.Written.Count);
    }

    [Fact]
    public void Continuous_output_is_never_written_to()
    {
        var conn = OpenAndFeedContinuous(StatusWord(1250));
        for (var i = 0; i < 10; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(250));
            conn.Feed(StatusWord(1250));
            Read();
            Thread.Sleep(10);
        }
        Assert.Empty(conn.Written);
    }

    [Fact]
    public void Fault_states_hide_the_weight()
    {
        OpenAndFeedContinuous(StatusWord(160000, over: true));
        var r = Read();
        Assert.Equal(ScaleStatus.OverWeight, r.Reading!.Status);
        Assert.Contains("'weight': None", V0Replies.ReadWeight(r.Reading, r.Port), StringComparison.Ordinal);
    }

    [Fact]
    public void Listing_order_default_first_then_configured_then_detected()
    {
        _inventory.Ports.Add(new PortInfo("COM7", "Prolific USB-to-Serial Comm Port (COM7)", null));
        _manager.RefreshInventory();
        _options.Serial.Add(new SerialScaleConfig { Port = "COM5", Name = "Bench" });
        _options.Serial.Add(new SerialScaleConfig { Port = "COM7", Name = "Dock 3" });
        _options.DefaultScaleId = "COM7";

        var list = _manager.ListScales();
        Assert.Equal(["COM7", "COM5"], list.Select(s => s.Port));
        Assert.Equal("Dock 3 (COM7)", list[0].Description);
        Assert.True(list[0].IsDefault);
    }

    [Fact]
    public void Plain_com_ports_are_not_listed_until_they_prove_to_be_scales()
    {
        Assert.Empty(_manager.ListScales());
        OpenAndFeedContinuous(StatusWord(1250));
        var entry = Assert.Single(_manager.ListScales());
        Assert.Equal("COM5", entry.Port);
        Assert.Equal("USB Serial Port (COM5)", entry.Description);
    }

    [Fact]
    public void Hot_plug_raises_a_debounced_change()
    {
        _options.Serial.Add(new SerialScaleConfig { Port = "COM6" });
        var fired = 0;
        _manager.ScalesChanged += () => fired++;

        _inventory.Ports.Add(new PortInfo("COM6", null, null));
        _manager.RefreshInventory();
        _manager.FireNotifyIfDue();
        Assert.Equal(0, fired); // debounced
        _time.Advance(TimeSpan.FromMilliseconds(500));
        _manager.FireNotifyIfDue();
        Assert.Equal(1, fired);
        Assert.Equal("COM6", Assert.Single(_manager.ListScales()).Port);

        _inventory.Ports.RemoveAll(p => p.Name == "COM6");
        _manager.RefreshInventory();
        _time.Advance(TimeSpan.FromMilliseconds(500));
        _manager.FireNotifyIfDue();
        Assert.Equal(2, fired);
        Assert.Empty(_manager.ListScales());
    }

    [Fact]
    public async Task Passive_detection_writes_nothing_and_finds_a_streaming_indicator()
    {
        var port = new PortInfo("COM5", "USB Serial Port (COM5)", null);
        var detect = _manager.DetectAsync(port, CancellationToken.None);
        Wait.Until(() => _factory.Opened.Any());
        var conn = _factory.Last("COM5");
        for (var i = 0; i < 3; i++) conn.Feed(StatusWord(1250, suppressZeros: true));

        var found = await detect;
        Assert.NotNull(found);
        Assert.Equal("status-word", found!.Protocol);
        Assert.Equal("9600 8N1", found.Line.ToString());
        Assert.Empty(conn.Written);
    }

    [Fact]
    public async Task Passive_detection_moves_on_when_a_line_setting_is_silent()
    {
        var port = new PortInfo("COM5", null, null);
        var detect = _manager.DetectAsync(port, CancellationToken.None);
        Wait.Until(() => _factory.Opened.Any());
        _time.Advance(SerialScaleReader.PassiveListen);
        Wait.Until(() => _factory.Opened.Count == 2);
        Assert.Equal("9600 7E1", _factory.Last("COM5").Line.ToString());
        for (var i = 0; i < 3; i++) _factory.Last("COM5").Feed("ST,GS,+0012.50lb\r\n");
        var found = await detect;
        Assert.Equal("generic", found!.Protocol);
        Assert.All(_factory.Opened, c => Assert.Empty(c.Written));
    }

    [Fact]
    public void Polling_ignores_its_own_echoed_W_and_switches_back_when_continuous_output_starts()
    {
        Read();
        Wait.Until(() => _factory.Opened.Any());
        var conn = _factory.Last("COM5");
        for (var i = 0; i < 8; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(250));
            Read();
            Thread.Sleep(20);
        }
        Wait.Until(() => !conn.Written.IsEmpty); // now polling with W<CR>

        for (var i = 0; i < 12; i++) conn.Feed("W\r"); // a loopback / null-modem echo is not a scale frame
        conn.Feed("ST,GS,+00012.40lb\r\n");
        conn.Feed("ST,GS,+00012.40lb\r\n");
        Wait.Until(() => Read().Reading is not null);
        Assert.Equal(12.40m, Read().Reading!.Value);
    }

    [Fact]
    public void Simulator_end_of_a_test_pair_is_never_listed()
    {
        _inventory.Ports.Add(new PortInfo("COM20", "FreightDesk Scale Simulator (COM20)", @"COM0COM\PORT\CNCA0"));
        _options.AlwaysListPortsNamed.Add("Scale");
        _manager.RefreshInventory();
        Assert.DoesNotContain(_manager.ListScales(), s => s.Port == "COM20");

        _options.HidePortsNamed.Clear();
        Assert.Contains(_manager.ListScales(), s => s.Port == "COM20");
    }
}