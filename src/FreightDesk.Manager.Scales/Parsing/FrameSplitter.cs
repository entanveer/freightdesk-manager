using System.Text;

namespace FreightDesk.Manager.Scales.Parsing;

/// <summary>
/// Splits a serial byte stream into frames (plan §5.3 generic parser rules): STX starts a
/// frame and discards anything before it; CR, LF and ETX end one. Frames are capped at
/// 256 bytes; on overflow the buffer is dropped and the splitter resyncs on the next
/// delimiter. Bytes map 1:1 to chars (Latin-1), so status-word bytes survive intact.
/// </summary>
public sealed class FrameSplitter
{
    public const int MaxFrameLength = 256;

    private const byte Stx = 0x02, Etx = 0x03, Lf = 0x0A, Cr = 0x0D;

    private readonly StringBuilder _buffer = new(64);
    private readonly bool _mask7Bit;
    private bool _overflow;

    /// <param name="mask7Bit">Clear bit 7 (parity) when the line is 7 data bits.</param>
    public FrameSplitter(bool mask7Bit = false) => _mask7Bit = mask7Bit;

    public int OverflowCount { get; private set; }

    public void Push(ReadOnlySpan<byte> data, List<string> frames)
    {
        foreach (var raw in data)
        {
            var b = _mask7Bit ? (byte)(raw & 0x7F) : raw;
            switch (b)
            {
                case Stx:
                    _buffer.Clear();
                    _overflow = false;
                    break;
                case Cr or Lf or Etx:
                    if (!_overflow && _buffer.Length > 0)
                        frames.Add(_buffer.ToString());
                    _buffer.Clear();
                    _overflow = false;
                    break;
                default:
                    if (_overflow) break;
                    if (_buffer.Length >= MaxFrameLength)
                    {
                        _buffer.Clear();
                        _overflow = true;
                        OverflowCount++;
                        break;
                    }
                    _buffer.Append((char)b);
                    break;
            }
        }
    }

    public void Reset()
    {
        _buffer.Clear();
        _overflow = false;
    }
}
