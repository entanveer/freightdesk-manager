using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using FreightDesk.Manager.Core.Printing;
using FreightDesk.Manager.Core.V0;
using Microsoft.Extensions.Logging;

namespace FreightDesk.Manager.Protocol;

/// <summary>
/// One WebSocket connection (plan §3.4). Frames are dispatched concurrently, so a long print never
/// delays <c>read_weight</c> replies on the same <c>fdoSocket</c>; replies are written by a single
/// sender in completion order. Malformed, empty or oversized frames are logged, never fatal.
/// </summary>
public sealed class ProtocolSession : IV0Connection
{
    private readonly WebSocket _socket;
    private readonly V0Dispatcher _dispatcher;
    private readonly ServerOptions _options;
    private readonly OriginPolicy _originPolicy;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Channel<string> _outgoing = Channel.CreateBounded<string>(new BoundedChannelOptions(256)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropWrite,
    });
    private readonly SemaphoreSlim _inFlight;
    private long _windowStartTicks;
    private int _windowCount;
    private long _dropped;

    public ProtocolSession(WebSocket socket, RequestContext context, string path, V0Dispatcher dispatcher, ServerOptions options,
        OriginPolicy originPolicy, TimeProvider time, ILogger logger)
    {
        _socket = socket;
        Context = context;
        Path = path;
        _dispatcher = dispatcher;
        _options = options;
        _originPolicy = originPolicy;
        _time = time;
        _logger = logger;
        _inFlight = new SemaphoreSlim(options.MaxInFlightPerConnection);
    }

    public RequestContext Context { get; }
    public string Path { get; }
    private volatile bool _wantsScalePush;
    public bool WantsScalePush { get => _wantsScalePush; set => _wantsScalePush = value; }

    /// <summary>Queues an unsolicited frame; dropped if the connection is not draining (slow or frozen tab).</summary>
    public bool TrySend(string text) => _outgoing.Writer.TryWrite(text);

    public async Task RunAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sender = SendLoopAsync(cts.Token);
        var pending = new List<Task>();
        try
        {
            await ReceiveLoopAsync(pending, cts.Token).ConfigureAwait(false);
        }
        finally
        {
            await cts.CancelAsync().ConfigureAwait(false);
            _outgoing.Writer.TryComplete();
            try { await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { /* jobs observe cancellation */ }
            try { await sender.ConfigureAwait(false); } catch (OperationCanceledException) { }
            if (_dropped > 0) _logger.LogInformation("Connection {ConnId}: {Dropped} frames dropped by rate limit", Context.ConnectionId, _dropped);
        }
    }

    private async Task ReceiveLoopAsync(List<Task> pending, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(8192);
        var message = new ArrayBufferWriter<byte>(1024);
        try
        {
            while (_socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                message.Clear();
                var oversized = false;
                WebSocketReceiveResult result;
                do
                {
                    result = await _socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await CloseQuietlyAsync().ConfigureAwait(false);
                        return;
                    }
                    if (!oversized && message.WrittenCount + result.Count <= _options.MaxFrameBytes)
                        message.Write(buffer.AsSpan(0, result.Count));
                    else
                        oversized = true;
                } while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text) continue;
                if (oversized)
                {
                    _logger.LogWarning("Connection {ConnId}: frame over {Max} bytes ignored", Context.ConnectionId, _options.MaxFrameBytes);
                    continue;
                }
                if (!AllowByRate())
                {
                    Interlocked.Increment(ref _dropped);
                    continue;
                }

                var text = Encoding.UTF8.GetString(message.WrittenSpan);
                pending.RemoveAll(t => t.IsCompleted);
                pending.Add(DispatchAsync(text, ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (WebSocketException ex)
        {
            _logger.LogDebug("Connection {ConnId} ended: {Message}", Context.ConnectionId, ex.Message);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task DispatchAsync(string text, CancellationToken ct)
    {
        if (!await _inFlight.WaitAsync(0, ct).ConfigureAwait(false))
        {
            Interlocked.Increment(ref _dropped);
            return;
        }
        try
        {
            string reply;
            if (V1Handler.TryParse(text, out var envelope))
            {
                reply = V1Handler.Handle(envelope!, _originPolicy.Mode);
            }
            else
            {
                var frame = V0Frame.Parse(text);
                if (frame.Command != "read_weight") // ~7/s per tab; too chatty for Information
                    _logger.LogDebug("Connection {ConnId}: v0 {Command}", Context.ConnectionId, frame.Command.Length == 0 ? "(empty)" : frame.Command);
                reply = await _dispatcher.HandleAsync(frame, this, ct).ConfigureAwait(false);
            }
            _outgoing.Writer.TryWrite(reply);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Connection {ConnId}: dispatch failed", Context.ConnectionId);
            _outgoing.Writer.TryWrite(V0Replies.Internal());
        }
        finally
        {
            _inFlight.Release();
        }
    }

    private async Task SendLoopAsync(CancellationToken ct)
    {
        await foreach (var text in _outgoing.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            if (_socket.State != WebSocketState.Open) return;
            try
            {
                await _socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
            }
            catch (WebSocketException)
            {
                return;
            }
        }
    }

    /// <summary>Fixed one-second window (plan §3.4: ≤ 50 messages/s; PR 2335 polls about 7/s per tab).</summary>
    private bool AllowByRate()
    {
        var now = _time.GetUtcNow().UtcTicks;
        if (now - _windowStartTicks >= TimeSpan.TicksPerSecond)
        {
            _windowStartTicks = now;
            _windowCount = 0;
        }
        return ++_windowCount <= _options.MaxMessagesPerSecond;
    }

    private async Task CloseQuietlyAsync()
    {
        try
        {
            if (_socket.State == WebSocketState.CloseReceived)
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (WebSocketException) { }
    }
}
