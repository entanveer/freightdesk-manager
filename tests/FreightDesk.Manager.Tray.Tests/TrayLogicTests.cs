namespace FreightDesk.Manager.Tray.Tests;

public class TrayLogicTests
{
    [Theory]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "--background" }, true)]
    [InlineData(new[] { "/background" }, true)]
    [InlineData(new[] { "--BACKGROUND" }, true)]
    [InlineData(new[] { "--show" }, false)]
    public void Background_switch_is_parsed(string[] args, bool background) =>
        Assert.Equal(background, TrayOptions.Parse(args).Background);

    [Theory]
    [InlineData("\"C:\\Users\\a\\AppData\\Local\\Programs\\freightdesk\\FreightDesk Print Manager.exe\" --hidden", true)]
    [InlineData("D:\\fdo_print_app\\dist\\win-unpacked\\freightdesk print manager.exe", true)]
    [InlineData("\"C:\\Program Files\\FreightDesk\\Manager\\FreightDesk.Manager.Tray.exe\" --background", false)]
    [InlineData(null, false)]
    public void Only_electron_run_values_count_as_legacy(string? command, bool legacy) =>
        Assert.Equal(legacy, LegacyCleanup.IsLegacyCommand(command));

    [Fact]
    public void Newer_release_is_offered_with_its_url()
    {
        var r = UpdateChecker.Evaluate("2.0.1",
            """{"os":"win","version":"2.1.0","url":"https://freightdesk.online/direct_printing_service?os=win&version=2.1.0","mandatory":false}""");
        Assert.Equal(UpdateOutcome.UpdateAvailable, r.Outcome);
        Assert.Equal("2.1.0", r.Latest);
        Assert.Equal("https://freightdesk.online/direct_printing_service?os=win&version=2.1.0", r.DownloadUrl!.AbsoluteUri);
    }

    [Theory]
    [InlineData("2.0.1")]
    [InlineData("2.0.0")]
    public void Same_or_older_release_is_up_to_date(string latest) =>
        Assert.Equal(UpdateOutcome.UpToDate, UpdateChecker.Evaluate("2.0.1", $$"""{"version":"{{latest}}"}""").Outcome);

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"version":"latest"}""")]
    [InlineData("""{"url":"https://freightdesk.online/x"}""")]
    public void Bad_answers_fail_cleanly(string json) =>
        Assert.Equal(UpdateOutcome.Failed, UpdateChecker.Evaluate("2.0.1", json).Outcome);

    [Theory]
    [InlineData("https://www.freightdesk.online/direct_printing_service?os=win", true)]
    [InlineData("http://freightdesk.online/direct_printing_service?os=win", false)]
    [InlineData("https://evil.example/FreightDeskManager.msi", false)]
    [InlineData("https://freightdesk.online.evil.example/x", false)]
    [InlineData("https://freightdesk.online:8443/x", false)]
    [InlineData(null, false)]
    public void Only_freightdesk_https_links_are_opened(string? url, bool kept)
    {
        var safe = UpdateChecker.SafeDownloadUrl(url);
        Assert.Equal(kept ? url : UpdateChecker.DefaultDownloadUrl.AbsoluteUri, safe.AbsoluteUri);
    }

    [Fact]
    public void Health_body_is_parsed()
    {
        var h = AgentHealth.Parse("""
            {"version":"2.0.1","uptimeSeconds":3725,"connections":2,"queueDepth":0,"printsToday":14,"originMode":"log",
             "scales":[{"port":"COM3","description":"Fairbanks FB2550","isDefault":true},{"port":"COM5","description":null,"isDefault":false}]}
            """);
        Assert.Equal("2.0.1", h.Version);
        Assert.Equal(2, h.Connections);
        Assert.Equal(14, h.PrintsToday);
        Assert.Equal([new ScaleEntry("COM3", "Fairbanks FB2550", true), new ScaleEntry("COM5", null, false)], h.Scales);
    }

    [Fact]
    public void Loadprinters_reply_gives_printer_names()
    {
        Assert.Equal(["Zebra ZP 450", @"\\srv\Dock's"],
            StatusProbe.ParseLoadPrinters(@"{'command': 'loadprinters', 'data': {'Zebra ZP 450': 'Zebra ZP 450', '\\\\srv\\Dock\u0027s': '\\\\srv\\Dock\u0027s'}}"));
        Assert.Empty(StatusProbe.ParseLoadPrinters("{'command': 'loadprinters', 'data': None}"));
    }

    [Fact]
    public void Printers_only_in_the_user_session_are_flagged()
    {
        var rows = StatusProbe.MergePrinters(["Zebra", "HP"], ["hp", "Microsoft Print to PDF"]);
        Assert.Equal(
            [new PrinterRow("Zebra", true, false), new PrinterRow("HP", true, true), new PrinterRow("Microsoft Print to PDF", false, true)],
            rows);
        Assert.Equal([new PrinterRow("Local", null, true)], StatusProbe.MergePrinters(null, ["Local"]));
    }

    [Fact]
    public void Tooltip_stays_within_the_notify_icon_limit()
    {
        var s = new StatusSnapshot(DateTimeOffset.Now, ServiceState.Running, true,
            new AgentHealth("2.0.1", 1, 12345, 0, 0, "log", []), null, null, null, []);
        Assert.True(StatusText.Tooltip(s).Length <= StatusText.MaxTooltip);
        Assert.Equal("Service running · 12345 pages connected", StatusText.Summary(s));
        Assert.Equal("Service stopped", StatusText.Summary(s with { Service = ServiceState.Stopped }));
        Assert.Equal("Service running · port not open", StatusText.Summary(s with { PortListening = false }));
    }

    [Fact]
    public void Tray_tooltip_shows_health_tabs_and_weight()
    {
        var s = new StatusSnapshot(DateTimeOffset.Now, ServiceState.Running, true,
            new AgentHealth("2.0.4", 1, 1, 0, 0, "log", []), null, null, null, []);
        Assert.Equal("FreightDesk Manager\nRunning \u00B7 1 tab \u00B7 12.40 lb", StatusText.Tooltip(s, "12.40 lb"));
        Assert.Equal("FreightDesk Manager\nRunning \u00B7 1 tab", StatusText.Tooltip(s, null));
        Assert.Equal(PillKind.Good, StatusText.Health(s));
        Assert.Equal(PillKind.Warn, StatusText.Health(s with { PortListening = false }));
        Assert.Equal(PillKind.Bad, StatusText.Health(s with { Service = ServiceState.Stopped }));
    }

    [Fact]
    public void Logs_collapse_consecutive_repeats_and_use_short_sources()
    {
        var t = DateTimeOffset.Now;
        LogEntry E(string m, int s) => new(t.AddSeconds(s), "Info", "Scales.SerialScaleReader", m, "service-1.log");
        var rows = LogsPanel.Collapse([E("a", 0), E("a", 1), E("a", 2), E("b", 3), E("a", 4)]);
        Assert.Equal([3, 1, 1], rows.Select(r => r.Count));
        Assert.Equal(t.AddSeconds(2), rows[0].Entry.Time);

        Assert.Equal("Scale", LogsPanel.ShortSource("Scales.ScaleManager"));
        Assert.Equal("Printer", LogsPanel.ShortSource("Printing.PrintQueue"));
        Assert.Equal("Socket", LogsPanel.ShortSource("Protocol.ProtocolSession"));
        Assert.Equal("Update", LogsPanel.ShortSource("Service.UpdateService"));
        Assert.Equal("Service", LogsPanel.ShortSource("Service.ManagerHost"));
        Assert.Equal("Tray", LogsPanel.ShortSource("tray"));
    }

    [Theory]
    [InlineData(12.4, 20)]
    [InlineData(1240, 2000)]
    [InlineData(0.5, 10)]
    public void Dial_full_scale_is_a_round_number_above_the_weight(double weight, int full) =>
        Assert.Equal((decimal)full, WeightDial.FullScale((decimal)weight));

    [Theory]
    [InlineData("https://freightdesk.online", "https://freightdesk.online/")]
    [InlineData("https://freightdesk.eniture-dev3.com/some/path", "https://freightdesk.eniture-dev3.com/")]
    [InlineData("https://www.freightdesk.online/", "https://www.freightdesk.online/")]
    [InlineData("http://127.0.0.1:8765", "http://127.0.0.1:8765/")]
    [InlineData("http://freightdesk.online", null)]
    [InlineData("https://evil.example", null)]
    [InlineData("https://freightdesk.online:8443", null)]
    [InlineData("https://user@freightdesk.online", null)]
    public void Update_base_url_is_limited_to_freightdesk_hosts_or_loopback(string text, string? expected) =>
        Assert.Equal(expected, UpdateChecker.ParseBase(text)?.AbsoluteUri);

    [Fact]
    public void Check_reply_carries_hash_and_size_for_the_installer()
    {
        var b = new Uri("https://freightdesk.eniture-dev3.com/");
        var r = UpdateChecker.Evaluate("2.0.4",
            """{"os":"win","version":"2.0.5","url":"https://freightdesk.eniture-dev3.com/direct_printing_service?os=win&version=2.0.5","sha256":"F1E3A27D0FA4BE1D57D3D5CC0DC82889F352BFA5208320BB1A92CF4C30D0E8D0","size":53235717,"mandatory":false,"notes":"Fixes"}""", b);
        Assert.Equal(UpdateOutcome.UpdateAvailable, r.Outcome);
        Assert.True(r.CanInstall);
        Assert.Equal("f1e3a27d0fa4be1d57d3d5cc0dc82889f352bfa5208320bb1a92cf4c30d0e8d0", r.Sha256);
        Assert.Equal(53235717, r.Size);
        Assert.Equal("Fixes", r.Notes);
        Assert.Equal("https://freightdesk.eniture-dev3.com/check_printing_service?os=win&current=2.0.4", new UpdateChecker(b).CheckUrl("2.0.4").AbsoluteUri);

        var noHash = UpdateChecker.Evaluate("2.0.4", """{"version":"2.0.5","url":"https://freightdesk.online/x","sha256":"nothex"}""");
        Assert.False(noHash.CanInstall);
        // A loopback link is used only when the base itself is loopback (local testing).
        Assert.Equal("https://freightdesk.online/direct_printing_service?os=win",
            UpdateChecker.SafeDownloadUrl("http://127.0.0.1:8765/direct_printing_service?os=win&version=2.0.5").AbsoluteUri);
    }

    [Fact]
    public void Downloaded_installer_must_match_size_and_sha256()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "hello");
            const string sha = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";
            Assert.True(UpdateChecker.Verify(path, sha, 5).Ok);
            Assert.False(UpdateChecker.Verify(path, sha, 6).Ok);
            Assert.False(UpdateChecker.Verify(path, new string('0', 64), 5).Ok);
        }
        finally
        {
            File.Delete(path);
        }
    }
}