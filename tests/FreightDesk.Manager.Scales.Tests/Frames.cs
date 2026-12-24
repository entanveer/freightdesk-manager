using System.Text;

namespace FreightDesk.Manager.Scales.Tests;

/// <summary>Builds device frames byte by byte from the protocol definitions.</summary>
public static class Frames
{
    public const char Stx = '\u0002', Etx = '\u0003', Cr = '\r', Lf = '\n';

    /// <summary>
    /// Status-word frame (Toledo / FAIRBANKS format, Fairbanks manual 51303 Appendix II.B).
    /// </summary>
    /// <param name="decimals">0..5 → status A decimal code decimals + 2.</param>
    /// <param name="incrementBy">1, 2 or 5.</param>
    /// <param name="suppressZeros">FAIRBANKS format: leading zeros sent as spaces.</param>
    public static string StatusWord(long digits, int decimals = 2, int incrementBy = 1, bool net = false, bool negative = false,
        bool over = false, bool motion = false, bool kg = false, bool powerUp = false, bool suppressZeros = false, long tare = 0,
        bool checksum = false)
    {
        var a = 0x20 | (decimals + 2) | (incrementBy switch { 1 => 0x08, 2 => 0x10, _ => 0x18 });
        var b = 0x20 | (net ? 0x01 : 0) | (negative ? 0x02 : 0) | (over ? 0x04 : 0) | (motion ? 0x08 : 0) | (kg ? 0x10 : 0) | (powerUp ? 0x40 : 0);
        const int c = 0x20;
        var weight = suppressZeros ? digits.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(6) : digits.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        var tareText = suppressZeros ? tare.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(6) : tare.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        var body = new StringBuilder().Append(Stx).Append((char)a).Append((char)b).Append((char)c).Append(weight).Append(tareText).Append(Cr);
        if (checksum) body.Append('\u0011');
        return body.ToString();
    }

    public static byte[] Bytes(string s) => Encoding.Latin1.GetBytes(s);

    /// <summary>Strips framing the way <see cref="Parsing.FrameSplitter"/> would and returns the single frame.</summary>
    public static string Body(string wire)
    {
        var frames = new List<string>();
        new Parsing.FrameSplitter().Push(Bytes(wire), frames);
        return Assert.Single(frames);
    }
}
