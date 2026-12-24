using System.Collections.Concurrent;
using FreightDesk.Manager.Core;
using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Core.V0;
using FreightDesk.Manager.Scales.Io;
using FreightDesk.Manager.Scales.Parsing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FreightDesk.Manager.Scales;

/// <summary>
/// Owns serial scales (v1 scope, D4′: serial/COM only). Implements plan §4.6:
/// listing order, hot-plug push, on-demand opening with idle close, line-setting rules,
/// answers from cache, and passive read-only detection (§5.3 stage 2).
/// </summary>
public sealed class ScaleManager : IScaleService, IAsyncDisposable
{
    private static readonly SerialLineSettings[] PassiveCandidates =
    [
        new(9600, 8, SerialParity.None, SerialStopBits.One),
        new(9600, 7, SerialParity.Even, SerialStopBits.One),
        new(2400, 7, SerialParity.Even, SerialStopBits.One),
        new(4800, 8, SerialParity.None, SerialStopBits.One),
        new(19200, 8, SerialParity.None, SerialStopBits.One),
    ];

    private readonly IOptionsMonitor<ScalesOptions> _options;
    private readonly ISerialPortFactory _factory;
    private readonly IPortInventory _inventory;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;

    private readonly object _gate = new();
    private readonly Dictionary<string, SerialScaleReader> _readers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTimeOffset Until, int Attempt, string Code)> _backoff = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DetectedScale> _detected = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _detecting = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _logThrottle = new(StringComparer.Ordinal);
    private readonly HashSet<string> _mismatchLogged = new(StringComparer.Ordinal);

    private volatile IReadOnlyDictionary<string, PortInfo> _ports = new Dictionary<string, PortInfo>();
    private string _lastSignature = "";
    private DateTimeOffset? _notifyDue;
    private CancellationTokenSource? _loopCts;
    private Task? _loop;

    public ScaleManager(IOptionsMonitor<ScalesOptions> options, ISerialPortFactory factory, IPortInventory inventory,
        TimeProvider time, ILoggerFactory loggerFactory)
    {
        _options = options;
        _factory = factory;
        _inventory = inventory;
        _time = time;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<ScaleManager>();
        options.OnChange(_ => ScheduleNotify());
    }

    public event Action? ScalesChanged;

    internal sealed record DetectedScale(string Port, SerialLineSettings Line, string Protocol, string? FriendlyName);

    private ScalesOptions Options => _options.CurrentValue;

    // ------------------------------------------------------------------ lifecycle

    public Task StartAsync(CancellationToken ct)
    {
        RefreshInventory();
        _lastSignature = Signature(ListScales());
        var loopCts = _loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _loop = Task.Run(() => LoopAsync(loopCts.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var nextInventory = _time.GetUtcNow();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), _time, ct).ConfigureAwait(false);
                var now = _time.GetUtcNow();
                if (now >= nextInventory)
                {
                    RefreshInventory();
                    nextInventory = now + TimeSpan.FromSeconds(Math.Max(1, Options.InventoryPollSeconds));
                }
                await SweepIdleAsync().ConfigureAwait(false);
                FireNotifyIfDue();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Scale manager loop error");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Called twice on shutdown: by the host, then by the service container.
        if (Interlocked.Exchange(ref _loopCts, null) is { } loopCts)
        {
            await loopCts.CancelAsync().ConfigureAwait(false);
            if (_loop is not null) await _loop.ConfigureAwait(false);
            loopCts.Dispose();
        }
        foreach (var cts in _detecting.Values) await cts.CancelAsync().ConfigureAwait(false);

        SerialScaleReader[] readers;
        lock (_gate)
        {
            readers = _readers.Values.ToArray();
            _readers.Clear();
        }
        foreach (var r in readers) await r.DisposeAsync().ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ inventory and listing

    /// <summary>Re-reads present COM ports; starts passive detection on newly arrived ports.</summary>
    internal void RefreshInventory()
    {
        IReadOnlyList<PortInfo> ports;
        try
        {
            ports = _inventory.GetPorts();
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "COM port inventory failed");
            return;
        }

        var previous = _ports;
        var next = ports.ToDictionary(p => p.Name, StringComparer.Ordinal);
        _ports = next;

        foreach (var gone in previous.Keys.Except(next.Keys))
        {
            _detected.TryRemove(gone, out _);
            if (_detecting.TryRemove(gone, out var cts)) cts.Cancel();
            _logger.LogInformation("COM port {Port} removed", gone);
        }

        foreach (var arrived in next.Values.Where(p => !previous.ContainsKey(p.Name)))
        {
            _logger.LogInformation("COM port {Port} present ({Name})", arrived.Name, arrived.FriendlyName ?? "unknown device");
            if (Options.AutoDetect.SerialPassive && !arrived.Excluded && !IsHidden(Options, arrived) && FindConfig(arrived.Name) is null)
                StartPassiveDetection(arrived);
        }

        CheckListChanged();
    }

    public IReadOnlyList<ScaleListEntry> ListScales()
    {
        var options = Options;
        var ports = _ports;
        var entries = new List<(ScaleListEntry Entry, int Rank)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var c in options.Serial)
        {
            var port = PortNames.Normalize(c.Port);
            if (!ports.TryGetValue(port, out var info) || info.Excluded || !seen.Add(port)) continue;
            var isDefault = IsDefault(options, c.EffectiveId, port);
            var name = string.IsNullOrWhiteSpace(c.Name) ? info.FriendlyName : $"{c.Name} ({port})";
            entries.Add((new ScaleListEntry(port, name ?? $"Serial scale ({port})", isDefault), isDefault ? 0 : 1));
        }

        foreach (var d in _detected.Values.OrderBy(d => d.Port, StringComparer.Ordinal))
        {
            if (!ports.TryGetValue(d.Port, out var dp) || IsHidden(options, dp) || !seen.Add(d.Port)) continue;
            var isDefault = IsDefault(options, d.Port, d.Port);
            // Current Device Manager name wins (it can be renamed after detection).
            var name = ports[d.Port].FriendlyName ?? d.FriendlyName;
            entries.Add((new ScaleListEntry(d.Port, name ?? $"Serial scale ({d.Port})", isDefault), isDefault ? 0 : 2));
        }

        // Named ports (e.g. "FreightDesk Virtual Scale (COM21)") are listed even with no data yet.
        foreach (var p in ports.Values.OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (p.Excluded || p.FriendlyName is null || seen.Contains(p.Name) || IsHidden(options, p)) continue;
            if (!options.AlwaysListPortsNamed.Any(n => n.Length > 0 && p.FriendlyName.Contains(n, StringComparison.OrdinalIgnoreCase))) continue;
            seen.Add(p.Name);
            var isDefault = IsDefault(options, p.Name, p.Name);
            entries.Add((new ScaleListEntry(p.Name, p.FriendlyName, isDefault), isDefault ? 0 : 3));
        }

        return entries.OrderBy(e => e.Rank).Select(e => e.Entry).ToList();
    }

    /// <summary>Ports named like <see cref="ScalesOptions.HidePortsNamed"/> (the simulator end of a test pair).</summary>
    internal static bool IsHidden(ScalesOptions o, PortInfo p) =>
        p.FriendlyName is { } n && o.HidePortsNamed.Any(h => h.Length > 0 && n.Contains(h, StringComparison.OrdinalIgnoreCase));

    private static bool IsDefault(ScalesOptions o, string id, string port) =>
        o.DefaultScaleId is { Length: > 0 } d &&
        (string.Equals(d, id, StringComparison.OrdinalIgnoreCase) || string.Equals(d, port, StringComparison.OrdinalIgnoreCase));

    private SerialScaleConfig? FindConfig(string port) =>
        Options.Serial.FirstOrDefault(c => string.Equals(PortNames.Normalize(c.Port), port, StringComparison.Ordinal));

    private static string Signature(IReadOnlyList<ScaleListEntry> list) =>
        string.Join('|', list.Select(e => $"{e.Port}:{e.Description}:{e.IsDefault}"));

    private void CheckListChanged()
    {
        var sig = Signature(ListScales());
        lock (_gate)
        {
            if (sig == _lastSignature) return;
            _lastSignature = sig;
        }
        ScheduleNotify();
    }

    private void ScheduleNotify()
    {
        lock (_gate) _notifyDue = _time.GetUtcNow() + TimeSpan.FromMilliseconds(500);
    }

    internal void FireNotifyIfDue()
    {
        lock (_gate)
        {
            if (_notifyDue is null || _time.GetUtcNow() < _notifyDue) return;
            _notifyDue = null;
        }
        try
        {
            ScalesChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ScalesChanged handler failed");
        }
    }

    // ------------------------------------------------------------------ read_weight

    public ReadWeightResult ReadWeight(string requestedPort, SerialLineSettings line)
    {
        var port = PortNames.Normalize(requestedPort);
        if (!PortNames.IsComPort(port))
            return Fail(port, ScaleErrorCodes.NotFound); // includes HID-… ids: no HID in v1 (D4′)

        if (!_ports.TryGetValue(port, out var info) || info.Excluded)
            return Fail(port, ScaleErrorCodes.NotFound);

        if (_detecting.TryRemove(port, out var detection))
        {
            // Demand wins over background detection; the next request opens the port.
            detection.Cancel();
            return Fail(port, ScaleErrorCodes.Connecting);
        }

        var options = Options;
        var config = FindConfig(port);
        var effectiveLine = line;
        if (config is not null)
        {
            effectiveLine = config.ToLineSettings();
            if (effectiveLine != line && _mismatchLogged.Add(port))
                _logger.LogInformation("read_weight for {Port} asked for {Requested}; using the tray-confirmed {Configured}", port, line, effectiveLine);
        }

        var now = _time.GetUtcNow();
        SerialScaleReader? toDispose = null;
        ReadWeightResult result;
        lock (_gate)
        {
            if (_readers.TryGetValue(port, out var reader))
            {
                if (reader.Fault != ReaderFault.None)
                {
                    _readers.Remove(port);
                    toDispose = reader;
                    var code = reader.Fault switch
                    {
                        ReaderFault.Busy => ScaleErrorCodes.Busy,
                        ReaderFault.NotFound => ScaleErrorCodes.NotFound,
                        _ => ScaleErrorCodes.Disconnected,
                    };
                    SetBackoff(port, code, now);
                    result = Fail(port, code);
                }
                else if (!reader.IsConfigured && reader.Line != line)
                {
                    result = Fail(port, ScaleErrorCodes.SettingsConflict);
                }
                else
                {
                    reader.Touch();
                    result = FromCache(reader, now, options);
                }
            }
            else if (_backoff.TryGetValue(port, out var b) && now < b.Until)
            {
                result = Fail(port, b.Code);
            }
            else
            {
                var r = new SerialScaleReader(port, effectiveLine, config, options, _factory, _time,
                    _loggerFactory.CreateLogger($"FreightDesk.Manager.Scales.Port.{port}"));
                _readers[port] = r;
                r.Start();
                result = Fail(port, ScaleErrorCodes.Connecting);
            }
        }

        if (toDispose is not null) _ = toDispose.DisposeAsync().AsTask();
        if (result.Error is { } error) LogThrottled(port, error);
        return result;
    }

    private ReadWeightResult FromCache(SerialScaleReader reader, DateTimeOffset now, ScalesOptions options)
    {
        var stale = TimeSpan.FromMilliseconds(options.StaleReadingMs);
        var latest = reader.Latest;
        if (latest is null || now - latest.At > stale)
        {
            if (latest is null && now - reader.OpenedAt < stale) return Fail(reader.Port, ScaleErrorCodes.Connecting);
            return Fail(reader.Port, reader.ParserMismatch ? ScaleErrorCodes.ParserMismatch : ScaleErrorCodes.Timeout);
        }

        _backoff.Remove(reader.Port);
        if (reader.HasHadReading && FindConfig(reader.Port) is null && !_detected.ContainsKey(reader.Port))
        {
            // A port typed on Scale Settings that turned out to be a scale is listed from now on.
            _ports.TryGetValue(reader.Port, out var info);
            _detected[reader.Port] = new DetectedScale(reader.Port, reader.Line, reader.ProtocolInUse ?? "auto", info?.FriendlyName);
            ScheduleNotify();
            _lastSignature = Signature(ListScales());
        }
        return new ReadWeightResult(reader.Port, latest, null);
    }

    private static ReadWeightResult Fail(string port, string code) => ReadWeightResult.Fail(port, code);

    private void SetBackoff(string port, string code, DateTimeOffset now)
    {
        var attempt = _backoff.TryGetValue(port, out var b) ? Math.Min(b.Attempt + 1, 5) : 0;
        var seconds = Math.Min(30, 1 << attempt) * (0.8 + Random.Shared.NextDouble() * 0.4);
        _backoff[port] = (now + TimeSpan.FromSeconds(seconds), attempt, code);
    }

    /// <summary>Closes ports with no request for <see cref="ScalesOptions.IdleCloseSeconds"/>, so other software can use the scale.</summary>
    internal async Task SweepIdleAsync()
    {
        var now = _time.GetUtcNow();
        var idle = TimeSpan.FromSeconds(Options.IdleCloseSeconds);
        List<SerialScaleReader>? closing = null;
        lock (_gate)
        {
            foreach (var (port, reader) in _readers)
            {
                if (now - reader.LastDemand > idle || (reader.Fault != ReaderFault.None && now - reader.LastDemand > TimeSpan.FromSeconds(5)))
                    (closing ??= new()).Add(reader);
            }
            if (closing is not null)
                foreach (var r in closing) _readers.Remove(r.Port);
        }
        if (closing is null) return;
        foreach (var r in closing) await r.DisposeAsync().ConfigureAwait(false);
    }

    private void LogThrottled(string port, string code)
    {
        if (code == ScaleErrorCodes.Connecting) return;
        var key = port + ":" + code;
        var now = _time.GetUtcNow();
        if (_logThrottle.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(1)) return;
        _logThrottle[key] = now;
        _logger.LogDebug("read_weight {Port}: {Code}", port, code);
    }

    // ------------------------------------------------------------------ passive detection (writes nothing)

    private void StartPassiveDetection(PortInfo port)
    {
        var cts = new CancellationTokenSource();
        if (!_detecting.TryAdd(port.Name, cts))
        {
            cts.Dispose();
            return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                var found = await DetectAsync(port, cts.Token).ConfigureAwait(false);
                if (found is not null)
                {
                    _detected[port.Name] = found;
                    _logger.LogInformation("Detected a scale on {Port}: {Protocol} at {Line}", port.Name, found.Protocol, found.Line);
                    CheckListChanged();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Passive detection on {Port} failed", port.Name);
            }
            finally
            {
                _detecting.TryRemove(new KeyValuePair<string, CancellationTokenSource>(port.Name, cts));
                cts.Dispose();
            }
        });
    }

    /// <summary>
    /// Opens the port read-only at each candidate line setting for 1.5 s and feeds the bytes to the
    /// continuous parsers. Three readings from the same parser make a candidate (plan §5.3 stage 2).
    /// </summary>
    internal async Task<DetectedScale?> DetectAsync(PortInfo port, CancellationToken ct)
    {
        foreach (var line in PassiveCandidates)
        {
            ct.ThrowIfCancellationRequested();
            ISerialConnection conn;
            try
            {
                conn = _factory.Open(port.Name, line, dtr: false, rts: false);
            }
            catch (ScalePortBusyException)
            {
                _logger.LogDebug("{Port} is in use by another program; not probing", port.Name);
                return null;
            }
            catch (ScalePortNotFoundException)
            {
                return null;
            }

            await using (conn.ConfigureAwait(false))
            {
                var parser = (CompositeParser)ScaleProtocols.CreatePassiveParser();
                var hits = await ListenAsync(conn, parser, line, ct).ConfigureAwait(false);
                if (hits >= 3)
                    return new DetectedScale(port.Name, line, parser.Locked?.Name ?? "auto", port.FriendlyName);
            }
        }
        return null;
    }

    private async Task<int> ListenAsync(ISerialConnection conn, CompositeParser parser, SerialLineSettings line, CancellationToken ct)
    {
        using var timer = new CancellationTokenSource(SerialScaleReader.PassiveListen, _time);
        using var window = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
        var splitter = new FrameSplitter(line.DataBits == 7);
        var frames = new List<string>();
        var buffer = new byte[512];
        var hits = 0;
        try
        {
            while (!window.IsCancellationRequested && hits < 3)
            {
                var n = await conn.ReadAsync(buffer, window.Token).ConfigureAwait(false);
                if (n == 0) break;
                frames.Clear();
                splitter.Push(buffer.AsSpan(0, n), frames);
                foreach (var f in frames)
                {
                    var r = parser.Parse(f);
                    if (r.Kind == ParseKind.Reading) hits++;
                    else if (r.Kind == ParseKind.NoMatch) hits = 0;
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        ct.ThrowIfCancellationRequested();
        return hits;
    }
}
