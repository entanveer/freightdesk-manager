using System.Text.RegularExpressions;
using FreightDesk.Manager.Core.Scales;

namespace FreightDesk.Manager.Scales.Parsing;

/// <summary>
/// Mettler Toledo SICS replies to <c>S</c>, <c>SI</c> and <c>SIR</c>:
/// <c>S S      1.250 kg</c> (stable), <c>S D      1.250 kg</c> (dynamic), <c>S I</c> (busy),
/// <c>S +</c> (overload), <c>S -</c> (underload). <c>ES</c>/<c>ET</c>/<c>EL</c> errors are ignored.
/// </summary>
public sealed partial class SicsParser : IFrameParser
{
    public string Name => "sics";

    [GeneratedRegex(@"^S\s+(?<st>[SD])\s+(?<num>[-+]?\s*\d+(?:\.\d+)?)\s*(?<unit>[A-Za-z]{1,3})?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Weight();

    [GeneratedRegex(@"^S\s+(?<st>[I+\-])\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Condition();

    [GeneratedRegex(@"^E[STL]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Error();

    public ParseResult Parse(string frame)
    {
        var m = Weight().Match(frame);
        if (m.Success)
        {
            if (!ParseHelpers.TryParseNumber(m.Groups["num"].Value, false, out var value, out var decimals))
                return ParseResult.NoMatch;
            var unitText = m.Groups["unit"].Value;
            var unit = WeightMath.ParseUnit(unitText);
            if (unitText.Length > 0 && unit is null) return ParseResult.NoMatch;
            var status = m.Groups["st"].Value == "S" ? ScaleStatus.Stable : ScaleStatus.Motion;
            return ParseResult.Of(new RawReading(value, unit, status, HasDeviceStatus: true, decimals));
        }

        var c = Condition().Match(frame);
        if (c.Success)
        {
            return c.Groups["st"].Value switch
            {
                "+" => ParseResult.Of(RawReading.Condition(ScaleStatus.OverWeight)),
                "-" => ParseResult.Of(RawReading.Condition(ScaleStatus.UnderZero) with { HasDeviceStatus = true }),
                _ => ParseResult.Ignored,
            };
        }

        return Error().IsMatch(frame) ? ParseResult.Ignored : ParseResult.NoMatch;
    }

    public void Reset() { }
}
