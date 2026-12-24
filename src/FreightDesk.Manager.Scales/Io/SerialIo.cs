using System.IO.Ports;
using FreightDesk.Manager.Core;

namespace FreightDesk.Manager.Scales.Io;

public sealed class ScalePortBusyException(string port, Exception inner)
    : IOException($"{port} is in use by another program.", inner);

public sealed class ScalePortNotFoundException(string port, Exception? inner = null)
    : IOException($"{port} does not exist.", inner);

/// <summary>An open serial port as a byte stream.</summary>
public interface ISerialConnection : IAsyncDisposable
{
    /// <summary>Returns 0 when the port was closed.</summary>
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct);
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct);
}

public interface ISerialPortFactory
{
    /// <exception cref="ScalePortBusyException">Another program holds the port.</exception>
    /// <exception cref="ScalePortNotFoundException">The port does not exist.</exception>
    ISerialConnection Open(string port, SerialLineSettings line, bool dtr, bool rts);
}

public sealed class SystemSerialPortFactory : ISerialPortFactory
{
    public ISerialConnection Open(string port, SerialLineSettings line, bool dtr, bool rts)
    {
        var sp = new SerialPort(port, line.Baud, MapParity(line.Parity), line.DataBits, MapStopBits(line.StopBits))
        {
            Handshake = Handshake.None,
            // Opening with DTR/RTS low avoids resetting microcontroller-based indicators (plan §5.3).
            DtrEnable = dtr,
            RtsEnable = rts,
            ReadBufferSize = 4096,
            WriteTimeout = 500,
        };
        try
        {
            sp.Open();
        }
        catch (UnauthorizedAccessException ex)
        {
            sp.Dispose();
            throw new ScalePortBusyException(port, ex);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            sp.Dispose();
            throw new ScalePortNotFoundException(port, ex);
        }
        return new Connection(sp);
    }

    private static Parity MapParity(SerialParity p) => p switch
    {
        SerialParity.Odd => Parity.Odd, SerialParity.Even => Parity.Even,
        SerialParity.Mark => Parity.Mark, SerialParity.Space => Parity.Space, _ => Parity.None,
    };

    private static StopBits MapStopBits(SerialStopBits s) => s switch
    {
        SerialStopBits.OnePointFive => StopBits.OnePointFive, SerialStopBits.Two => StopBits.Two, _ => StopBits.One,
    };

    private sealed class Connection(SerialPort port) : ISerialConnection
    {
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
        {
            // SerialStream ignores cancellation once a read is pending; disposing the port ends it.
            await using var reg = ct.Register(() => { try { port.Close(); } catch (IOException) { } });
            try
            {
                return await port.BaseStream.ReadAsync(buffer, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException || (ex is OperationCanceledException or IOException && ct.IsCancellationRequested))
            {
                return 0;
            }
        }

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct) =>
            await port.BaseStream.WriteAsync(data, ct).ConfigureAwait(false);

        public ValueTask DisposeAsync()
        {
            try { port.Close(); } catch (IOException) { }
            port.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
