using System.Collections.Concurrent;
using System.Net;
using FreightDesk.Manager.Core.Printing;
using FreightDesk.Manager.Core.V0;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FreightDesk.Manager.Printing.Tests;

internal sealed class Monitor<T>(T value) : IOptionsMonitor<T>
{
    public T CurrentValue => value;
    public T Get(string? name) => value;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}

/// <summary>Serves canned responses by URL.</summary>
internal sealed class FakeHttp : HttpMessageHandler
{
    public ConcurrentDictionary<string, Func<HttpResponseMessage>> Routes { get; } = new();
    public ConcurrentQueue<string> Requests { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!.AbsoluteUri;
        Requests.Enqueue(url);
        return Task.FromResult(Routes.TryGetValue(url, out var f) ? f() : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    public static HttpResponseMessage Pdf() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(TestPdf.Create()) };

    public static HttpResponseMessage Redirect(string to)
    {
        var r = new HttpResponseMessage(HttpStatusCode.Found);
        r.Headers.Location = new Uri(to);
        return r;
    }
}

public class LabelDownloaderTests : IDisposable
{
    private readonly FakeHttp _http = new();
    private readonly LabelDownloader _downloader;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fdm-dl-" + Guid.NewGuid().ToString("N"));

    public LabelDownloaderTests()
    {
        Directory.CreateDirectory(_dir);
        _downloader = new LabelDownloader(new HttpClient(_http), new Monitor<DownloadOptions>(new DownloadOptions { MaxBytes = 4096 }),
            NullLogger<LabelDownloader>.Instance);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private string Target() => Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".pdf");

    [Theory]
    [InlineData("http://freightdesk.online/bol_labels/a.pdf")]
    [InlineData("https://127.0.0.1/a.pdf")]
    [InlineData("https://[::1]/a.pdf")]
    [InlineData("https://user:pw@freightdesk.online/a.pdf")]
    [InlineData("https://freightdesk.online:8443/a.pdf")]
    [InlineData("https://intranet.local/a.pdf")]
    [InlineData("https://freightdesk.online.evil.example/a.pdf")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData(@"\\server\share\a.pdf")]
    [InlineData("bol_labels/a.pdf")]
    public void Rejects_urls_outside_the_policy(string url) =>
        Assert.Throws<DownloadRejectedException>(() => _downloader.Validate(url));

    [Fact]
    public async Task Downloads_an_allowed_pdf()
    {
        _http.Routes["https://freightdesk.online/bol_labels/a.pdf"] = FakeHttp.Pdf;
        var file = Target();
        await _downloader.DownloadAsync("https://freightdesk.online/bol_labels/a.pdf", file, CancellationToken.None);
        Assert.True(LabelDownloader.LooksLikePdf(file));
    }

    [Fact]
    public async Task Follows_allowed_redirects_and_rechecks_each_hop()
    {
        _http.Routes["https://freightdesk.online/a.pdf"] = () => FakeHttp.Redirect("https://www.freightdesk.online/a.pdf");
        _http.Routes["https://www.freightdesk.online/a.pdf"] = FakeHttp.Pdf;
        await _downloader.DownloadAsync("https://freightdesk.online/a.pdf", Target(), CancellationToken.None);

        _http.Routes["https://freightdesk.online/b.pdf"] = () => FakeHttp.Redirect("https://169.254.169.254/latest/meta-data");
        await Assert.ThrowsAsync<DownloadRejectedException>(() => _downloader.DownloadAsync("https://freightdesk.online/b.pdf", Target(), CancellationToken.None));
    }

    [Fact]
    public async Task Rejects_oversized_and_non_pdf_content()
    {
        _http.Routes["https://freightdesk.online/big.pdf"] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[5000]) };
        await Assert.ThrowsAsync<DownloadRejectedException>(() => _downloader.DownloadAsync("https://freightdesk.online/big.pdf", Target(), CancellationToken.None));

        _http.Routes["https://freightdesk.online/page.pdf"] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>login</html>") };
        await Assert.ThrowsAsync<DownloadRejectedException>(() => _downloader.DownloadAsync("https://freightdesk.online/page.pdf", Target(), CancellationToken.None));
    }

    [Fact]
    public async Task Retries_server_errors()
    {
        var calls = 0;
        _http.Routes["https://freightdesk.online/flaky.pdf"] = () => ++calls == 1 ? new HttpResponseMessage(HttpStatusCode.BadGateway) : FakeHttp.Pdf();
        await _downloader.DownloadAsync("https://freightdesk.online/flaky.pdf", Target(), CancellationToken.None);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Does_not_retry_client_errors()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => _downloader.DownloadAsync("https://freightdesk.online/missing.pdf", Target(), CancellationToken.None));
        Assert.Single(_http.Requests);
    }

    [Fact]
    public void Redacts_tracking_numbers_in_logs() =>
        Assert.Equal("https://freightdesk.online/bol_labels/1Z9…abel", LabelDownloader.Redact(new Uri("https://freightdesk.online/bol_labels/1Z999AA10123456784_pdf_small_label")));
}

public class PrintQueueTests : IAsyncLifetime
{
    private sealed class FakeResolver : IPrinterResolver
    {
        public List<PrinterInfo> Printers { get; } =
        [
            new("Zebra A", "USB001", "ZDesigner ZD420", 0, 0),
            new("Zebra B", "USB002", "ZDesigner ZD420", 0, 0),
            new("Microsoft Print to PDF", "PORTPROMPT:", "Microsoft Print To PDF", 0, 0),
        ];
        public PrinterInfo? Resolve(string requested) =>
            PrinterNameResolver.Resolve(requested, Printers.Select(p => p.Name).ToList()) is { } n ? Printers.First(p => p.Name == n) : null;
    }

    private sealed class FakePdfPrinter : IPdfPrinter
    {
        public ConcurrentQueue<(string Printer, int Files, PdfPrintSettings Settings, DateTime Start, DateTime End)> Calls { get; } = new();
        public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(50);
        private int _active;
        public int MaxConcurrentPerPrinter { get; private set; }
        private readonly ConcurrentDictionary<string, int> _perPrinter = new();

        public void Print(PrinterInfo printer, IReadOnlyList<string> pdfFiles, PdfPrintSettings settings, CancellationToken ct)
        {
            Assert.All(pdfFiles, f => Assert.True(LabelDownloader.LooksLikePdf(f)));
            var n = _perPrinter.AddOrUpdate(printer.Name, 1, (_, v) => v + 1);
            MaxConcurrentPerPrinter = Math.Max(MaxConcurrentPerPrinter, n);
            Interlocked.Increment(ref _active);
            var start = DateTime.UtcNow;
            Thread.Sleep(Delay);
            Interlocked.Decrement(ref _active);
            _perPrinter.AddOrUpdate(printer.Name, 0, (_, v) => v - 1);
            Calls.Enqueue((printer.Name, pdfFiles.Count, settings, start, DateTime.UtcNow));
        }
    }

    private readonly FakeHttp _http = new();
    private readonly FakePdfPrinter _pdf = new();
    private readonly string _spool = Path.Combine(Path.GetTempPath(), "fdm-spool-" + Guid.NewGuid().ToString("N"));
    private PrintQueue _queue = null!;
    private static readonly RequestContext Ctx = new("c1", "https://freightdesk.online");

    public Task InitializeAsync()
    {
        _http.Routes["https://freightdesk.online/bol_labels/a.pdf"] = FakeHttp.Pdf;
        _http.Routes["https://freightdesk.online/bol_labels/b.pdf"] = FakeHttp.Pdf;
        var downloader = new LabelDownloader(new HttpClient(_http), new Monitor<DownloadOptions>(new DownloadOptions()), NullLogger<LabelDownloader>.Instance);
        _queue = new PrintQueue(new FakeResolver(), _pdf, downloader, new Monitor<PrintingOptions>(new PrintingOptions { SpoolDirectory = _spool }),
            NullLogger<PrintQueue>.Instance);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _queue.DisposeAsync();
        if (Directory.Exists(_spool)) Directory.Delete(_spool, true);
    }

    private static V0PrintRequest Req(string printer, string paper = "4x6", string label = "parcel_label", params string[] urls) =>
        new(printer, paper, urls.Length == 0 ? ["https://freightdesk.online/bol_labels/a.pdf"] : urls, label);

    [Fact]
    public async Task Jobs_to_one_printer_are_sequential_and_spool_is_cleaned()
    {
        var jobs = Enumerable.Range(0, 10).Select(_ => _queue.PrintAsync(Req("Zebra A"), Ctx, CancellationToken.None)).ToArray();
        var results = await Task.WhenAll(jobs);
        Assert.All(results, r => Assert.True(r.Success));
        Assert.Equal(10, _pdf.Calls.Count);
        Assert.Equal(1, _pdf.MaxConcurrentPerPrinter);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_spool));
        Assert.Equal(10, _queue.PrintsToday);
    }

    [Fact]
    public async Task Different_printers_run_in_parallel()
    {
        _pdf.Delay = TimeSpan.FromMilliseconds(300);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Task.WhenAll(_queue.PrintAsync(Req("Zebra A"), Ctx, CancellationToken.None), _queue.PrintAsync(Req("Zebra B"), Ctx, CancellationToken.None));
        Assert.True(sw.ElapsedMilliseconds < 550, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Multiple_urls_are_one_job()
    {
        var r = await _queue.PrintAsync(Req("Zebra A", urls: ["https://freightdesk.online/bol_labels/a.pdf", "https://freightdesk.online/bol_labels/b.pdf"]), Ctx, CancellationToken.None);
        Assert.True(r.Success);
        Assert.Equal(2, Assert.Single(_pdf.Calls).Files);
    }

    [Fact]
    public async Task Rejections()
    {
        Assert.Equal(PrintOutcomeCode.PrinterNotFound, (await _queue.PrintAsync(Req("Brother"), Ctx, CancellationToken.None)).Code);
        Assert.Equal(PrintOutcomeCode.PrinterRequiresUserSession, (await _queue.PrintAsync(Req("Microsoft Print to PDF"), Ctx, CancellationToken.None)).Code);
        Assert.Equal(PrintOutcomeCode.UrlNotAllowed, (await _queue.PrintAsync(Req("Zebra A", urls: ["https://evil.example/a.pdf"]), Ctx, CancellationToken.None)).Code);
        Assert.Equal(PrintOutcomeCode.DownloadFailed, (await _queue.PrintAsync(Req("Zebra A", urls: ["https://freightdesk.online/none.pdf"]), Ctx, CancellationToken.None)).Code);
        Assert.Empty(_pdf.Calls);
    }

    [Fact]
    public async Task Parcel_label_on_letter_prints_actual_size()
    {
        await _queue.PrintAsync(Req("Zebra A", paper: "8x11", label: "fedex_parcel_label"), Ctx, CancellationToken.None);
        await _queue.PrintAsync(Req("Zebra A", paper: "8x11", label: "ltl_labels"), Ctx, CancellationToken.None);
        var calls = _pdf.Calls.ToArray();
        Assert.Equal(LayoutMode.Actual, calls[0].Settings.Mode);
        Assert.Equal(LayoutMode.Fit, calls[1].Settings.Mode);
    }
}
