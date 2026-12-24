using System.Text.RegularExpressions;
using FreightDesk.Manager.Core.Scales;

namespace FreightDesk.Manager.Scales.Parsing;

/// <summary>
/// NCI / Brecknell / Avery reply to <c>W&lt;CR&gt;</c>:
/// <c>&lt;LF&gt;&lt;weight&gt;&lt;unit&gt;&lt;CR&gt;&lt;LF&gt;&lt;status bytes&gt;&lt;CR&gt;&lt;ETX&gt;</c>.
/// The weight line and the status line arrive as two frames, so this parser is stateful.
/// Status bytes are 0x30–0x3F. Byte 1: bit 0 motion, bit 1 at zero, bit 2 RAM error, bit 3
/// EEPROM error. Byte 2: bit 0 under capacity, bit 1 over capacity, bit 2 ROM error, bit 3
/// calibration error. Byte 3 (optional): bit 1 net, bit 2 initial-zero error.
/// </summary>
public sealed partial class NciParser : IFrameParser
{
    private RawReading? _pending;

    public string Name => "nci";

    [GeneratedRegex(@"^\s*(?<num>[-+]?\s*\d+(?:\.\d+)?)\s*(?<unit>lb|LB|kg|KG|oz|OZ|g|G)?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex WeightLine();

    [GeneratedRegex(@"^\s*(?<c>\^{3,}|_{3,}|-{3,})\s*(?<unit>lb|LB|kg|KG|oz|OZ|g|G)?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ConditionLine();

    [GeneratedRegex(@"^[0-?]{2,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex StatusLine();

    public ParseResult Parse(string frame)
    {
        if (StatusLine().IsMatch(frame))
        {
            if (_pending is null) return ParseResult.Ignored;
            var reading = ApplyStatus(_pending, frame);
            _pending = null;
            return ParseResult.Of(reading);
        }

        var m = WeightLine().Match(frame);
        if (m.Success && ParseHelpers.TryParseNumber(m.Groups["num"].Value, false, out var value, out var decimals))
        {
            _pending = new RawReading(value, WeightMath.ParseUnit(m.Groups["unit"].Value), ScaleStatus.Unknown, HasDeviceStatus: false, decimals);
            return ParseResult.Pending;
        }

        var c = ConditionLine().Match(frame);
        if (c.Success)
        {
            var status = c.Groups["c"].Value[0] switch { '^' => ScaleStatus.OverWeight, '_' => ScaleStatus.UnderZero, _ => ScaleStatus.Fault };
            _pending = RawReading.Condition(status, WeightMath.ParseUnit(c.Groups["unit"].Value));
            return ParseResult.Pending;
        }

        return ParseResult.NoMatch;
    }

    public void Reset() => _pending = null;

    private static RawReading ApplyStatus(RawReading weight, string status)
    {
        int b1 = status[0] & 0x0F, b2 = status[1] & 0x0F, b3 = status.Length > 2 ? status[2] & 0x0F : 0;

        ScaleStatus s;
        if ((b1 & 0x0C) != 0 || (b2 & 0x04) != 0) s = ScaleStatus.Fault;
        else if ((b2 & 0x08) != 0) s = ScaleStatus.RequiresCalibration;
        else if ((b3 & 0x04) != 0) s = ScaleStatus.RequiresRezero;
        else if ((b2 & 0x02) != 0) s = ScaleStatus.OverWeight;
        else if ((b2 & 0x01) != 0) s = ScaleStatus.UnderZero;
        else if ((b1 & 0x01) != 0) s = ScaleStatus.Motion;
        else if ((b1 & 0x02) != 0) s = ScaleStatus.Zero;
        else s = weight.Status == ScaleStatus.Unknown ? ScaleStatus.Stable : weight.Status;

        var value = weight.Value;
        if (s == ScaleStatus.UnderZero && value > 0) value = -value;
        var kind = (b3 & 0x02) != 0 ? WeightKind.Net : WeightKind.Gross;
        return weight with { Value = value, Status = s, HasDeviceStatus = true, Kind = kind };
    }
}
