using FreightDesk.Manager.Core;
using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Scales.Io;
using FreightDesk.Manager.Scales.Parsing;
using Microsoft.Extensions.Logging;

namespace FreightDesk.Manager.Scales;

internal enum ReaderFault { None, Busy, NotFound, Disconnected }

/// <summary>
/// Reads one COM port: opens it, optionally sends the preset's read-only request while there is
/// demand, parses frames, applies stability and keeps the latest reading for answering
/// <c>read_weight</c> from cache (plan §4.6 rules 4–7, §5.3).
/// </summary>
internal sealed class SerialScaleReader : IAsyncDisposable
{
    /// <summary>Auto mode listens this long for continuous output before it starts polling.</summary>
    public static readonly TimeSpan PassiveListen = TimeSpan.FromMilliseconds(1500);

    private readonly ISerialPortFactory _factory;
    private readonly SerialScaleConfig? _config;
    private readonly ScalesOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _cts = new();
    private readonly StabilityFilter _stability;
    private readonly object _parseLock = new();
    private readonly WeightUnit _defaultUnit;

    private IFrameParser _parser;
    private byte[] _request;
    private bool _autoPassive;
    private IFrameParser? _continuousFallback; // auto mode, after switching to W polling: continuous data still wins
    private bool _echoLogged;
    private Task? _run;
    private long _lastDemandTicks;
    private int _misses;
    private volatile ScaleReading? _latest;

    public SerialScaleReader(string port, SerialLineSettings line, SerialScaleConfig? config, ScalesOptions options,
        ISerialPortFactory factory, TimeProvider time, ILogger logger)
    {
        Port = port;
        Line = line;
        _config = config;
        _options = options;
        _factory = factory;
        _time = time;
        _logger = logger;
        _stability = new StabilityFilter(config?.Stability ?? options.Stability, time);
        _defaultUnit = config?.DefaultUnit ?? WeightUnit.Lb;
        OpenedAt = time.GetUtcNow();
        _lastDemandTicks = OpenedAt.UtcTicks;

        var protocol = config?.Protocol ?? ScaleProtocols.Auto;
        if (protocol == ScaleProtocols.Auto)
        {
            _autoPassive = true;
            _parser = ScaleProtocols.CreatePassiveParser(config);
            _request = [];
        }
        else
        {
            var preset = ScaleProtocols.Get(protocol);
            _parser = preset.CreateParser(config);
            _request = config?.PollCommand is null ? preset.DefaultRequest : EscapedBytes.Decode(config.PollCommand);
        }
    }

    public string Port { get; }
    public SerialLineSettings Line { get; }
    public bool IsConfigured => _config is not null;
    public DateTimeOffset OpenedAt { get; }
    public ReaderFault Fault { get; private set; }
    public bool ParserMismatch { get; private set; }
    public ScaleReading? Latest => _latest;
    public bool HasHadReading { get; private set; }

    /// <summary>Name of the parser that produced readings (e.g. "status-word", "sma").</summary>
    public string? ProtocolInUse { get; private set; }

    public string? LastRawFrame { get; private set; }

    public DateTimeOffset LastDemand => new(Interlocked.Read(ref _lastDemandTicks), TimeSpan.Zero);

    public void Touch() => Interlocked.Exchange(ref _lastDemandTicks, _time.GetUtcNow().UtcTicks);

    private bool DemandActive => _time.GetUtcNow() - LastDemand < TimeSpan.FromMilliseconds(_options.DemandWindowMs);

    public void Start() => _run = Task.Run(() => RunAsync(_cts.Token));

    private async Task RunAsync(CancellationToken ct)
    {
        ISerialConnection conn;
        try
        {
            conn = _factory.Open(Port, Line, _config?.Dtr ?? false, _config?.Rts ?? false);
        }
        catch (ScalePortBusyException)
        {
            Fault = ReaderFault.Busy;
            return;
        }
        catch (ScalePortNotFoundException)
        {
            Fault = ReaderFault.NotFound;
            return;
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "Could not open {Port}", Port);
            Fault = ReaderFault.Disconnected;
            return;
        }

        _logger.LogInformation("Opened scale port {Port} at {Line} ({Protocol})", Port, Line, _config?.Protocol ?? ScaleProtocols.Auto);
        await using (conn.ConfigureAwait(false))
        {
            using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var poll = PollLoopAsync(conn, loopCts.Token);
            await ReadLoopAsync(conn, ct).ConfigureAwait(false);
            await loopCts.CancelAsync().ConfigureAwait(false);
            try { await poll.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }

    private async Task ReadLoopAsync(ISerialConnection conn, CancellationToken ct)
    {
        var buffer = new byte[512];
        var frames = new List<string>(8);
        var splitter = new FrameSplitter(mask7Bit: Line.DataBits == 7);
        while (!ct.IsCancellationRequested)
        {
            int n;
            try
            {
                n = await conn.ReadAsync(buffer, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _logger.LogInformation("Scale port {Port} disconnected: {Message}", Port, ex.Message);
                Fault = ReaderFault.Disconnected;
                return;
            }

            if (n == 0)
            {
                if (!ct.IsCancellationRequested)
                {
                    _logger.LogInformation("Scale port {Port} closed", Port);
                    Fault = ReaderFault.Disconnected;
                }
                return;
            }

            frames.Clear();
            lock (_parseLock)
            {
                splitter.Push(buffer.AsSpan(0, n), frames);
                foreach (var frame in frames)
                    HandleFrame(frame);
            }
        }
    }

    private void HandleFrame(string frame)
    {
        // Our own request coming back (a loopback cable, or a null-modem pair with nothing on the far end) is not data.
        if (_request.Length > 0 && IsEcho(frame))
        {
            if (!_echoLogged)
            {
                _echoLogged = true;
                _logger.LogDebug("Scale port {Port}: ignoring echoed request {Frame}", Port, EscapedBytes.Describe(_request));
            }
            return;
        }

        LastRawFrame = frame;
        var result = _parser.Parse(frame);
        if (result.Kind == ParseKind.NoMatch && _continuousFallback is not null)
        {
            // Polling got no parseable answer, but the device may have started streaming (simulator opened late).
            var cont = _continuousFallback.Parse(frame);
            if (cont.Kind == ParseKind.Reading)
            {
                _parser = _continuousFallback;
                _continuousFallback = null;
                _request = [];
                _logger.LogInformation("Scale port {Port}: continuous output detected, stopped polling", Port);
                result = cont;
            }
        }
        switch (result.Kind)
        {
            case ParseKind.Reading:
                _misses = 0;
                ParserMismatch = false;
                HasHadReading = true;
                ProtocolInUse = (_parser as CompositeParser)?.Locked?.Name ?? _parser.Name;
                _latest = _stability.Process(result.Reading!, _defaultUnit);
                break;
            case ParseKind.NoMatch:
                if (++_misses == CompositeParser.UnlockAfter && !ParserMismatch)
                {
                    ParserMismatch = true;
                    _logger.LogInformation("Scale port {Port}: {Count} frames could not be parsed; last raw frame {Frame}",
                        Port, _misses, EscapedBytes.Describe(System.Text.Encoding.Latin1.GetBytes(frame)));
                }
                break;
        }
    }

    private async Task PollLoopAsync(ISerialConnection conn, CancellationToken ct)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Clamp(_config?.PollMs ?? 250, 100, 5000));
        var started = _time.GetUtcNow();
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(interval, _time, ct).ConfigureAwait(false);

            if (_autoPassive && !HasHadReading && _time.GetUtcNow() - started >= PassiveListen)
            {
                // Nothing continuous arrived: switch to the read-only SMA/NCI request (§4.6 rule 6).
                lock (_parseLock)
                {
                    _autoPassive = false;
                    _parser = ScaleProtocols.CreatePolledParser(_config);
                    _request = ScaleProtocols.PollW;
                    _continuousFallback = ScaleProtocols.CreatePassiveParser(_config);
                    _misses = 0;
                }
                _logger.LogInformation("Scale port {Port}: no continuous output, polling with W\\r", Port);
            }

            if (_request.Length == 0 || !DemandActive) continue;
            try
            {
                await conn.WriteAsync(_request, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
            {
                _logger.LogDebug("Write to {Port} failed: {Message}", Port, ex.Message);
            }
        }
    }

    private bool IsEcho(string frame)
    {
        var sent = System.Text.Encoding.Latin1.GetString(_request).Trim();
        return sent.Length > 0 && string.Equals(frame.Trim(), sent, StringComparison.Ordinal);
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_run is not null)
        {
            try { await _run.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (TimeoutException) { _logger.LogInformation("Scale port {Port} did not close within 5 s", Port); }
            catch (OperationCanceledException) { }
        }
        _cts.Dispose();
        _logger.LogInformation("Closed scale port {Port}", Port);
    }
}
