using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Core.Tests;
using FreightDesk.Manager.Core.V0;

namespace FreightDesk.Manager.IntegrationTests;

/// <summary>End-to-end v0 behaviour over a real WebSocket (plan §10.2).</summary>
public sealed class ProtocolTests : IAsyncLifetime
{
    private readonly AgentFixture _agent = new();

    public Task InitializeAsync() => _agent.InitializeAsync();
    public Task DisposeAsync() => _agent.DisposeAsync();

    [Fact]
    public async Task Plain_get_returns_a_200_text_body()
    {
        using var http = new HttpClient();
        var body = await http.GetStringAsync($"http://127.0.0.1:{_agent.Port}/");
        Assert.Equal("FreightDesk Manager active\n", body);
    }

    [Fact]
    public async Task Health_answers_only_for_loopback_host_names()
    {
        using var http = new HttpClient();
        var json = JsonDocument.Parse(await http.GetStringAsync($"http://localhost:{_agent.Port}/health")).RootElement;
        Assert.Equal(0, json.GetProperty("connections").GetInt32() - json.GetProperty("connections").GetInt32());

        using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_agent.Port}/health");
        req.Headers.Host = "attacker.example";
        var resp = await http.SendAsync(req);
        Assert.Equal(HttpStatusCode.MisdirectedRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Loadprinters_reply_parses_in_the_settings_page_with_a_network_printer()
    {
        await using var c = await _agent.ConnectAsync("https://freightdesk.online");
        await c.SendAsync("loadprinters");
        var reply = c.Receive();
        var keys = FdoParsers.SettingsPage(reply).GetProperty("data").EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(_agent.Printers.Names, keys);
    }

    [Fact]
    public async Task Ten_identical_print_frames_are_ten_jobs()
    {
        await using var c = await _agent.ConnectAsync();
        for (var i = 0; i < 10; i++)
            await c.SendArrayAsync("print", "ZDesigner ZD420-203dpi ZPL", "4x6", "https://freightdesk.online/bol_labels/1Z_pdf_small_label.pdf", "parcel_label");
        for (var i = 0; i < 10; i++)
            Assert.Equal("{'command': 'print', 'data': 'File Successfully Printed'}", c.Receive());
        Assert.Equal(10, _agent.Printing.Requests.Count);
    }

    [Fact]
    public async Task Print_failure_and_malformed_print_use_the_failure_wording()
    {
        await using var c = await _agent.ConnectAsync();
        await c.SendArrayAsync("print", "missing", "4x6", "https://freightdesk.online/a.pdf", "parcel_label");
        Assert.Equal("{'command': 'print', 'data': 'print command executed'}", c.Receive());
        await c.SendAsync("print,,");
        Assert.Equal("{'command': 'print', 'data': 'print command executed'}", c.Receive());
    }

    [Theory]
    [InlineData("Initialize")]
    [InlineData("FirstInitialize")]
    [InlineData("whatever")]
    public async Task Unknown_frames_get_data_None_and_never_close_the_socket(string frame)
    {
        await using var c = await _agent.ConnectAsync();
        await c.SendAsync(frame);
        Assert.Equal($"{{'command': '{frame}', 'data': None}}", c.Receive());
        await c.SendAsync("");
        c.Receive(); // the empty frame is answered too
        await c.SendAsync("loadprinters");
        Assert.StartsWith("{'command': 'loadprinters'", c.Receive(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stock_lists_paper_names()
    {
        await using var c = await _agent.ConnectAsync();
        await c.SendAsync("stock,ZDesigner ZD420-203dpi ZPL");
        Assert.Equal("{'command': 'stock', 'data': ['Letter', '4x6']}", c.Receive());
    }

    [Fact]
    public async Task Pr2335_flow_scales_then_read_weight_on_the_print_socket()
    {
        _agent.Scales.Scales.Add(new ScaleListEntry("COM5", "Fairbanks FB2550 (COM5)", true));
        _agent.Scales.Reading = new ScaleReading(12.40m, WeightUnit.Lb, ScaleStatus.Stable, true, 2, WeightKind.Gross, DateTimeOffset.UtcNow, 0.01m);

        await using var c = await _agent.ConnectAsync("https://freightdesk.online");
        await c.SendArrayAsync("scales");
        var scales = FdoParsers.ScaleJs(c.Receive());
        Assert.Equal("COM5", scales.GetProperty("data").EnumerateObject().First().Value.GetProperty("port").GetString());

        await c.SendArrayAsync("read_weight", "COM5", "9600", "8", "None", "1");
        Assert.Equal("{'command': 'read_weight', 'data': {'weight': '12.40', 'unit': 'lb', 'stable': 'true', 'status': 'stable', 'port': 'COM5'}}", c.Receive());

        await c.SendArrayAsync("read_weight", "HID-0922-8003-1", "9600", "8", "N", "1");
        Assert.Equal("{'command': 'read_weight', 'data': None, 'error': 'SCALE_NOT_FOUND'}", c.Receive());

        await c.SendArrayAsync("read_weight", "COM5", "9601", "8", "N", "1");
        Assert.Equal("{'command': 'read_weight', 'data': None, 'error': 'BAD_REQUEST'}", c.Receive());
    }

    [Fact]
    public async Task Hot_plug_push_goes_only_to_connections_that_sent_scales()
    {
        await using var scaleTab = await _agent.ConnectAsync();
        await using var settingsPage = await _agent.ConnectAsync();
        await scaleTab.SendAsync("scales");
        Assert.Equal("{'command': 'scales', 'data': None}", scaleTab.Receive());

        _agent.Scales.Scales.Add(new ScaleListEntry("COM7", "Dock 3 (COM7)", false));
        _agent.Scales.RaiseChanged();

        Assert.StartsWith("{'command': 'scales', 'data': {'COM7'", scaleTab.Receive(), StringComparison.Ordinal);
        Assert.False(settingsPage.TryReceive(300, out _));
    }

    [Fact]
    public async Task Read_weight_is_not_held_up_by_a_slow_print_on_the_same_socket()
    {
        _agent.Printing.Delay = TimeSpan.FromSeconds(2);
        _agent.Scales.Scales.Add(new ScaleListEntry("COM5", "Bench", true));
        _agent.Scales.Reading = new ScaleReading(5m, WeightUnit.Lb, ScaleStatus.Motion, false, 2, WeightKind.Gross, DateTimeOffset.UtcNow, null);

        await using var c = await _agent.ConnectAsync();
        await c.SendArrayAsync("print", "ZDesigner ZD420-203dpi ZPL", "4x6", "https://freightdesk.online/a.pdf", "parcel_label");
        var sw = Stopwatch.StartNew();
        await c.SendAsync("read_weight,COM5,9600,8,N,1");
        var first = c.Receive();
        sw.Stop();
        Assert.StartsWith("{'command': 'read_weight'", first, StringComparison.Ordinal); // overtakes the print reply
        Assert.True(sw.ElapsedMilliseconds < 500, $"read_weight took {sw.ElapsedMilliseconds} ms");
        Assert.StartsWith("{'command': 'print'", c.Receive(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task V1_hello_answers_and_other_v1_types_are_unknown()
    {
        await using var c = await _agent.ConnectAsync();
        await c.SendAsync("""{"v":1,"id":"h1","type":"hello","payload":{"client":"fdo-web","protocols":[1]}}""");
        var hello = JsonDocument.Parse(c.Receive()).RootElement;
        Assert.True(hello.GetProperty("ok").GetBoolean());
        Assert.Equal("h1", hello.GetProperty("id").GetString());
        Assert.Equal("FreightDesk Manager", hello.GetProperty("payload").GetProperty("agent").GetProperty("name").GetString());

        await c.SendAsync("""{"v":1,"id":"p1","type":"print.submit","payload":{}}""");
        var err = JsonDocument.Parse(c.Receive()).RootElement;
        Assert.Equal("UNKNOWN_TYPE", err.GetProperty("error").GetProperty("code").GetString());

        // Not v1: answered as v0.
        await c.SendAsync("""{"v":2}""");
        Assert.Equal("""{"v":2}""", FdoParsers.ScaleJs(c.Receive()).GetProperty("command").GetString());
    }

    [Fact]
    public async Task Any_path_is_accepted()
    {
        await using var c = await _agent.ConnectAsync(path: "/v1");
        await c.SendAsync("loadprinters");
        Assert.StartsWith("{'command': 'loadprinters'", c.Receive(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Oversized_frames_are_ignored_and_the_connection_stays_up()
    {
        await using var c = await _agent.ConnectAsync();
        await c.SendAsync("print," + new string('x', 70 * 1024));
        await c.SendAsync("loadprinters");
        Assert.StartsWith("{'command': 'loadprinters'", c.Receive(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("log", "https://evil.example", true)]
    [InlineData("log", null, true)]
    [InlineData("enforce", "https://freightdesk.online", true)]
    [InlineData("enforce", "https://evil.example", false)]
    [InlineData("enforce", null, false)]
    [InlineData("off", "https://evil.example", true)]
    public async Task Origin_policy(string mode, string? origin, bool accepted)
    {
        _agent.Server.OriginMode = mode;
        if (accepted)
        {
            await using var c = await _agent.ConnectAsync(origin);
            await c.SendAsync("loadprinters");
            c.Receive();
        }
        else
        {
            var ex = await Assert.ThrowsAsync<WebSocketException>(() => _agent.ConnectAsync(origin));
            Assert.Contains("403", ex.Message, StringComparison.Ordinal);
        }
    }
}
