using System.Text.RegularExpressions;
using FreightDesk.Manager.Core.Scales;

namespace FreightDesk.Manager.Scales.Parsing;

/// <summary>
/// SMA standard scale response, reply to <c>W&lt;CR&gt;</c>:
/// <c>&lt;LF&gt;&lt;s&gt;&lt;r&gt;&lt;n&gt;&lt;m&gt;&lt;f&gt;&lt;xxxxxx.xxx&gt;&lt;uuu&gt;&lt;CR&gt;</c>
/// (Fairbanks 51303 Appendix III; also NCI/Brecknell, Rice Lake, Cardinal in SMA mode).
/// s: Z centre of zero, O over, U under, E zero error, I initial-zero error, T tare error, space none.
/// r: range digit. n: G gross, T tare, N net. m: M motion, space stable. f: reserved.
/// </summary>
public sealed partial class SmaParser : IFrameParser
{
    public string Name => "sma";

    // \G: matched from offset 5, after the five status characters.
    [GeneratedRegex(@"\G\s*(?:(?<num>[-+]?\s*\d+(?:\.\d+)?)|(?<dash>-{3,}|={3,}))\s*(?<unit>[A-Za-z#]{0,3})\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Body();

    public ParseResult Parse(string frame)
    {
        if (frame.Length < 7) return ParseResult.NoMatch;
        char s = frame[0], r = frame[1], n = frame[2], m = frame[3];
        if (s is not ('Z' or 'O' or 'U' or 'E' or 'I' or 'T' or ' ')) return ParseResult.NoMatch;
        if (r is < '1' or > '9') return ParseResult.NoMatch;
        if (n is not ('G' or 'T' or 'N' or 'g' or 't' or 'n')) return ParseResult.NoMatch;
        if (m is not ('M' or ' ')) return ParseResult.NoMatch;

        var match = Body().Match(frame, 5);
        if (!match.Success || match.Index != 5) return ParseResult.NoMatch;

        var unitText = match.Groups["unit"].Value;
        var unit = WeightMath.ParseUnit(unitText);
        if (unitText.Length > 0 && unit is null) return ParseResult.NoMatch;

        var kind = char.ToUpperInvariant(n) switch { 'N' => WeightKind.Net, 'T' => WeightKind.Tare, _ => WeightKind.Gross };

        if (s is 'E' or 'I') return ParseResult.Of(RawReading.Condition(ScaleStatus.RequiresRezero, unit));
        if (s == 'T') return ParseResult.Of(RawReading.Condition(ScaleStatus.Fault, unit));
        if (match.Groups["dash"].Success) return ParseResult.Of(RawReading.Condition(ScaleStatus.Fault, unit));

        if (!ParseHelpers.TryParseNumber(match.Groups["num"].Value, false, out var value, out var decimals))
            return ParseResult.NoMatch;

        var status = s switch
        {
            'Z' => ScaleStatus.Zero,
            'O' => ScaleStatus.OverWeight,
            'U' => ScaleStatus.UnderZero,
            _ => m == 'M' ? ScaleStatus.Motion : ScaleStatus.Stable,
        };
        if (status == ScaleStatus.Zero) value = 0m;
        if (status == ScaleStatus.UnderZero && value > 0) value = -value;

        return ParseResult.Of(new RawReading(value, unit, status, HasDeviceStatus: true, decimals, Kind: kind));
    }

    public void Reset() { }
}
