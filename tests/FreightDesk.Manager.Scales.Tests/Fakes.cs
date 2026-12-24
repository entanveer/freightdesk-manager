using System.Collections.Concurrent;
using System.Threading.Channels;
using FreightDesk.Manager.Core;
using FreightDesk.Manager.Scales.Io;
using Microsoft.Extensions.Options;

namespace FreightDesk.Manager.Scales.Tests;

public sealed class FakeConnection : ISerialConnection
{
    private readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>();
    public ConcurrentQueue<byte[]> Written { get; } = new();
    public bool Disposed { get; private set; }

    public string Port { get; init; } = "";
    public SerialLineSettings Line { get; init; } = SerialLineSettings.Default9600_8N1;

    public void Feed(string data) => _incoming.Writer.TryWrite(Frames.Bytes(data));

    public void Unplug() => _incoming.Writer.TryComplete(new IOException("The device was removed."));

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        try
        {
            var chunk = await _incoming.Reader.ReadAsync(ct);
            chunk.CopyTo(buffer);
            return chunk.Length;
        }
        catch (ChannelClosedException ex) when (ex.InnerException is IOException io)
        {
            throw io;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        Written.Enqueue(data.ToArray());
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        _incoming.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}

public sealed class FakeSerialFactory : ISerialPortFactory
{
    public ConcurrentDictionary<string, string> Busy { get; } = new();
    public ConcurrentQueue<FakeConnection> Opened { get; } = new();

    public ISerialConnection Open(string port, SerialLineSettings line, bool dtr, bool rts)
    {
        if (Busy.ContainsKey(port)) throw new ScalePortBusyException(port, new UnauthorizedAccessException());
        var c = new FakeConnection { Port = port, Line = line };
        Opened.Enqueue(c);
        return c;
    }

    public FakeConnection Last(string port) => Opened.Last(c => c.Port == port);
}

public sealed class FakeInventory : IPortInventory
{
    public List<PortInfo> Ports { get; } = new();
    public IReadOnlyList<PortInfo> GetPorts() => Ports.ToList();
}

public sealed class StaticOptions<T>(T value) : IOptionsMonitor<T>
{
    public T CurrentValue { get; set; } = value;
    public T Get(string? name) => CurrentValue;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}

public static class Wait
{
    /// <summary>Spins (real time) until the condition holds; background reader loops run on the thread pool.</summary>
    public static void Until(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Condition not met in time.");
            Thread.Sleep(5);
        }
    }
}
