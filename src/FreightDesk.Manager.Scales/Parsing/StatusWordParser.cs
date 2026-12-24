using FreightDesk.Manager.Core.Scales;

namespace FreightDesk.Manager.Scales.Parsing;

/// <summary>
/// Status-word continuous/demand output: <c>&lt;STX&gt;&lt;A&gt;&lt;B&gt;&lt;C&gt;&lt;GGGGGG&gt;&lt;TTTTTT&gt;&lt;CR&gt;[CHK]</c>.
/// Covers Mettler Toledo "continuous output" (leading zeros sent) and the Fairbanks
/// "FAIRBANKS" format (same layout, leading zeros suppressed as spaces), per Fairbanks
/// FB2550 manual 51303 Rev. 5, Appendix II.B. STX is stripped by <see cref="FrameSplitter"/>.
/// </summary>
/// <remarks>
/// Status word A: bits 0–2 decimal position (0 = ×100, 1 = ×10, 2 = ×1, 3..7 = 1..5 decimals);
/// bits 3–4 increment (01 = by 1, 10 = by 2, 11 = by 5); bit 5 always 1; bit 6 always 0.
/// Status word B: bit 0 net, bit 1 negative, bit 2 over capacity, bit 3 motion, bit 4 kg (else lb),
/// bit 5 always 1, bit 6 power-up (not yet zeroed). Status word C is not used.
/// </remarks>
public sealed class StatusWordParser : IFrameParser
{
    public string Name => "status-word";

    public ParseResult Parse(string frame)
    {
        // A B C + 6 weight + 6 tare; some indicators omit the tare field.
        if (frame.Length is not (15 or >= 17)) return ParseResult.NoMatch;

        int a = frame[0], b = frame[1];
        if ((a & 0x60) != 0x20 || (b & 0x20) != 0x20) return ParseResult.NoMatch;

        var decimalCode = a & 0x07;
        var incrementCode = (a >> 3) & 0x03;
        if (incrementCode == 0) return ParseResult.NoMatch;

        if (!TryDigits(frame.AsSpan(3, 6), out var raw)) return ParseResult.NoMatch;
        if (frame.Length >= 17 && !TryDigits(frame.AsSpan(9, 6), out _)) return ParseResult.NoMatch;

        var increment = incrementCode switch { 1 => 1m, 2 => 2m, _ => 5m };
        var scale = ParseHelpers.Pow10(2 - decimalCode); // code 2 = ×1
        var decimals = Math.Max(0, decimalCode - 2);

        var value = raw * scale;
        if ((b & 0x02) != 0) value = -value;

        ScaleStatus status;
        if ((b & 0x04) != 0) status = ScaleStatus.OverWeight;
        else if ((b & 0x40) != 0) status = ScaleStatus.RequiresRezero;
        else if ((b & 0x08) != 0) status = ScaleStatus.Motion;
        else status = ScaleStatus.Stable;

        var unit = (b & 0x10) != 0 ? WeightUnit.Kg : WeightUnit.Lb;
        var kind = (b & 0x01) != 0 ? WeightKind.Net : WeightKind.Gross;

        return ParseResult.Of(new RawReading(value, unit, status, HasDeviceStatus: true, decimals, increment * scale, kind));
    }

    public void Reset() { }

    /// <summary>Six chars of digits, optionally with leading spaces (Fairbanks zero suppression).</summary>
    private static bool TryDigits(ReadOnlySpan<char> field, out decimal value)
    {
        value = 0m;
        var seenDigit = false;
        foreach (var c in field)
        {
            if (c == ' ')
            {
                if (seenDigit) return false; // only leading spaces
                continue;
            }
            if (c is < '0' or > '9') return false;
            seenDigit = true;
            value = value * 10m + (c - '0');
        }
        return seenDigit;
    }
}
