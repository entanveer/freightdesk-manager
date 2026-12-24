using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Threading.Channels;
using FreightDesk.Manager.Core.Printing;
using FreightDesk.Manager.Core.V0;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FreightDesk.Manager.Printing;

/// <summary>Printer lookup the queue needs (the winspool catalog in production, a fake in tests).</summary>
public interface IPrinterResolver
{
    PrinterInfo? Resolve(string requested);
}

[SupportedOSPlatform("windows")]
public sealed class CatalogResolver(WinSpoolPrinterCatalog catalog) : IPrinterResolver
{
    public PrinterInfo? Resolve(string requested) => catalog.Resolve(requested);
}

/// <summary>
/// Print jobs (plan Â§3.6.1): one channel and one consumer per printer, so jobs to a printer are
/// strictly ordered and never collide; different printers run in parallel up to a limit.
/// A v0 <c>print</c> with N <c>::</c>-separated URLs is one job with N documents; FDO's copies
/// arrive as N frames and become N jobs (no coalescing).
/// </summary>
public sealed class PrintQueue : IPrintService, IAsyncDisposable
{
    private sealed record Job(string Id, PrinterInfo Printer, V0PrintRequest Request, RequestContext Context,
        TaskCompletionSource<PrintOutcome> Done, CancellationToken Ct);

    private readonly IPrinterResolver _printers;
    private readonly IPdfPrinter _pdf;
    private readonly LabelDownloader _downloader;
    private readonly IOptionsMonitor<PrintingOptions> _options;
    private readonly ILogger<PrintQueue> _logger;
    private readonly IUserSessionPrintHandoff? _userSession;
    private readonly ConcurrentDictionary<string, Channel<Job>> _queues = new(StringComparer.Ordinal);
    private readonly ConcurrentBag<Task> _workers = new();
    private readonly SemaphoreSlim _parallel;
    private readonly CancellationTokenSource _stopping = new();
    private int _disposed;
    private int _printsToday;
    private DateOnly _today = DateOnly.FromDateTime(DateTime.Now);

    public PrintQueue(IPrinterResolver printers, IPdfPrinter pdf, LabelDownloader downloader, IOptionsMonitor<PrintingOptions> options,
        ILogger<PrintQueue> logger, IUserSessionPrintHandoff? userSession = null)
    {
        _userSession = userSession;
        _printers = printers;
        _pdf = pdf;
        _downloader = downloader;
        _options = options;
        _logger = logger;
        _parallel = new SemaphoreSlim(Math.Max(1, options.CurrentValue.MaxParallelPrinters));
        SweepSpool();
    }

    /// <summary>Resets at local midnight (fixes the Electron counter, plan Â§3.7).</summary>
    public int PrintsToday
    {
        get
        {
            RollDay();
            return _printsToday;
        }
    }

    public int QueueDepth => _queues.Values.Sum(q => q.Reader.Count);

    public Task<PrintOutcome> PrintAsync(V0PrintRequest request, RequestContext context, CancellationToken ct)
    {
        var printer = _printers.Resolve(request.Printer);
        if (printer is null)
        {
            _logger.LogWarning("Print from {ConnId}: printer '{Printer}' is not installed or not visible to the service", context.ConnectionId, request.Printer);
            return Task.FromResult(new PrintOutcome(PrintOutcomeCode.PrinterNotFound));
        }
        if (printer.RequiresUserSession && _userSession is null)
        {
            _logger.LogInformation("Print to {Printer} needs a user session (Save dialog) and no tray hand-off is configured", printer.Name);
            return Task.FromResult(new PrintOutcome(PrintOutcomeCode.PrinterRequiresUserSession));
        }

        foreach (var url in request.Urls)
        {
            try
            {
                _downloader.Validate(url);
            }
            catch (DownloadRejectedException ex)
            {
                _logger.LogWarning("Print from {ConnId} (origin {Origin}) rejected: {Reason}", context.ConnectionId, context.Origin ?? "none", ex.Message);
                return Task.FromResult(new PrintOutcome(PrintOutcomeCode.UrlNotAllowed, ex.Message));
            }
        }

        var job = new Job(Guid.NewGuid().ToString("N")[..12], printer, request, context,
            new TaskCompletionSource<PrintOutcome>(TaskCreationOptions.RunContinuationsAsynchronously), ct);
        var queue = _queues.GetOrAdd(printer.Name, name =>
        {
            var ch = Channel.CreateBounded<Job>(new BoundedChannelOptions(Math.Max(1, _options.CurrentValue.MaxQueuePerPrinter))
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait,
            });
            _workers.Add(Task.Run(() => ConsumeAsync(name, ch.Reader)));
            return ch;
        });

        if (!queue.Writer.TryWrite(job))
        {
            _logger.LogWarning("Queue for {Printer} is full; job rejected", printer.Name);
            return Task.FromResult(new PrintOutcome(PrintOutcomeCode.QueueFull));
        }
        _logger.LogInformation("Job {JobId}: {Docs} document(s) to {Printer}, paper '{Paper}', {LabelType}",
            job.Id, request.Urls.Count, printer.Name, request.Paper, request.LabelType);
        return job.Done.Task;
    }

    private async Task ConsumeAsync(string printer, ChannelReader<Job> reader)
    {
        try
        {
            await foreach (var job in reader.ReadAllAsync(_stopping.Token).ConfigureAwait(false))
            {
                await _parallel.WaitAsync(_stopping.Token).ConfigureAwait(false);
                try
                {
                    job.Done.TrySetResult(await RunJobAsync(job).ConfigureAwait(false));
                }
                finally
                {
                    _parallel.Release();
                }
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            while (reader.TryRead(out var job)) job.Done.TrySetResult(new PrintOutcome(PrintOutcomeCode.PrintFailed, "service stopping"));
        }
        _logger.LogDebug("Queue for {Printer} stopped", printer);
    }

    private async Task<PrintOutcome> RunJobAsync(Job job)
    {
        var o = _options.CurrentValue;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(job.Ct, _stopping.Token);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, o.JobTimeoutSeconds)));
        var dir = Path.Combine(o.EffectiveSpoolDirectory, job.Id);
        try
        {
            Directory.CreateDirectory(dir);
            var files = new List<string>(job.Request.Urls.Count);
            for (var i = 0; i < job.Request.Urls.Count; i++)
            {
                // GUID-based names, never derived from input (fixes Electron path traversal / collisions, Â§1.8).
                var file = Path.Combine(dir, $"{i}.pdf");
                await _downloader.DownloadAsync(job.Request.Urls[i], file, cts.Token).ConfigureAwait(false);
                files.Add(file);
            }

            var settings = BuildSettings(job, o);
            if (job.Printer.RequiresUserSession && _userSession is not null)
            {
                // Save-dialog printers: printed by the tray on the user's desktop, or saved to a folder (A3.6.7).
                var handoff = await _userSession.PrintAsync(job.Id, job.Printer, files, settings, cts.Token).ConfigureAwait(false);
                if (handoff.Error is not null) return new PrintOutcome(PrintOutcomeCode.PrintFailed, handoff.Error);
            }
            else
            {
                await Task.Run(() => _pdf.Print(job.Printer, files, settings, cts.Token), cts.Token).ConfigureAwait(false);
            }

            RollDay();
            Interlocked.Increment(ref _printsToday);
            _logger.LogInformation("Job {JobId} printed on {Printer}", job.Id, job.Printer.Name);
            return PrintOutcome.Printed;
        }
        catch (DownloadRejectedException ex)
        {
            _logger.LogWarning("Job {JobId}: download rejected: {Reason}", job.Id, ex.Message);
            return new PrintOutcome(PrintOutcomeCode.DownloadFailed, ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !_stopping.IsCancellationRequested && !job.Ct.IsCancellationRequested)
        {
            _logger.LogWarning("Job {JobId}: download failed: {Message}", job.Id, ex.Message);
            return new PrintOutcome(PrintOutcomeCode.DownloadFailed, ex.Message);
        }
        catch (InvalidDataException ex)
        {
            _logger.LogWarning("Job {JobId}: {Message}", job.Id, ex.Message);
            return new PrintOutcome(PrintOutcomeCode.UnsupportedFormat, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Job {JobId} failed on {Printer}", job.Id, job.Printer.Name);
            return new PrintOutcome(PrintOutcomeCode.PrintFailed, ex.Message);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static PdfPrintSettings BuildSettings(Job job, PrintingOptions o)
    {
        o.PrinterOverrides.TryGetValue(job.Printer.Name, out var ov);
        var defaultMode = LayoutRules.DefaultMode(job.Request.LabelType, job.Request.Paper);
        var isParcelOnLetter = defaultMode == LayoutMode.Actual;
        var mode = ParseMode(isParcelOnLetter ? ov?.ParcelLayout : ov?.DocumentLayout) ?? defaultMode;
        var rotation = (ov?.Rotate ?? "auto") switch
        {
            "0" => RotationSetting.R0, "90" => RotationSetting.R90, "180" => RotationSetting.R180, "270" => RotationSetting.R270,
            _ => RotationSetting.Auto,
        };
        var label = string.IsNullOrWhiteSpace(job.Request.LabelType) ? "document" : job.Request.LabelType;
        return new PdfPrintSettings(job.Request.Paper, mode, rotation, ov?.ApplyPaper ?? true, Math.Clamp(o.DefaultRenderDpiCap, 72, 1200),
            $"FreightDesk {label} {job.Id}");
    }

    private static LayoutMode? ParseMode(string? s) => s?.ToLowerInvariant() switch
    {
        "fit" => LayoutMode.Fit, "actual" => LayoutMode.Actual, "fill" => LayoutMode.Fill, _ => null,
    };

    private void RollDay()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (today == _today) return;
        _today = today;
        Interlocked.Exchange(ref _printsToday, 0);
    }

    /// <summary>Deletes spool folders older than 24 h (left behind by a crash).</summary>
    private void SweepSpool()
    {
        try
        {
            var root = new DirectoryInfo(_options.CurrentValue.EffectiveSpoolDirectory);
            if (!root.Exists) return;
            foreach (var d in root.EnumerateDirectories().Where(d => d.CreationTimeUtc < DateTime.UtcNow.AddHours(-24)))
            {
                try { d.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Spool sweep failed");
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Registered under two names, so the service container disposes it twice.
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _stopping.CancelAsync().ConfigureAwait(false);
        foreach (var q in _queues.Values) q.Writer.TryComplete();
        try { await Task.WhenAll(_workers).WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false); } catch (TimeoutException) { }
        _stopping.Dispose();
    }
}
