using System.Text.RegularExpressions;
using FreightDesk.Manager.Core.Scales;

namespace FreightDesk.Manager.Scales.Parsing;

public sealed class RegexParserOptions
{
    /// <summary>Pattern with named groups: <c>value</c> (required), optional <c>sign</c>, <c>unit</c>, <c>status</c>, <c>kind</c>.</summary>
    public required string Pattern { get; set; }
    public bool DecimalComma { get; set; }
    public string[] MotionTokens { get; set; } = ["M", "MO", "D", "US"];
    public string[] StableTokens { get; set; } = ["ST", "S"];
    public string[] OverTokens { get; set; } = ["O", "OL", "+"];
    public string[] UnderTokens { get; set; } = ["U", "UL", "-"];
}

/// <summary>User-defined protocol (plan §5.3 <c>regex</c> preset), configured in the tray.</summary>
public sealed class RegexParser : IFrameParser
{
    private readonly RegexParserOptions _options;
    private readonly Regex _regex;

    public RegexParser(RegexParserOptions options)
    {
        _options = options;
        _regex = new Regex(options.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
        if (_regex.GroupNumberFromName("value") < 0)
            throw new ArgumentException("The pattern must contain a named group 'value'.", nameof(options));
    }

    public string Name => "regex";

    public ParseResult Parse(string frame)
    {
        Match m;
        try
        {
            m = _regex.Match(frame);
        }
        catch (RegexMatchTimeoutException)
        {
            return ParseResult.NoMatch;
        }
        if (!m.Success) return ParseResult.NoMatch;

        var text = (m.Groups["sign"].Success ? m.Groups["sign"].Value : string.Empty) + m.Groups["value"].Value;
        if (!ParseHelpers.TryParseNumber(text, _options.DecimalComma, out var value, out var decimals))
            return ParseResult.NoMatch;

        var unit = m.Groups["unit"].Success ? WeightMath.ParseUnit(m.Groups["unit"].Value) : null;

        var kind = WeightKind.Unknown;
        if (m.Groups["kind"].Success)
        {
            kind = m.Groups["kind"].Value.Trim().ToUpperInvariant() switch
            {
                "G" or "GR" or "GS" or "GROSS" => WeightKind.Gross,
                "N" or "NT" or "NET" => WeightKind.Net,
                "T" or "TR" or "TARE" => WeightKind.Tare,
                _ => WeightKind.Unknown,
            };
        }

        if (!m.Groups["status"].Success)
            return ParseResult.Of(new RawReading(value, unit, ScaleStatus.Unknown, false, decimals, Kind: kind));

        var st = m.Groups["status"].Value.Trim();
        var status = Has(_options.OverTokens, st) ? ScaleStatus.OverWeight
            : Has(_options.UnderTokens, st) ? ScaleStatus.UnderZero
            : Has(_options.MotionTokens, st) ? ScaleStatus.Motion
            : Has(_options.StableTokens, st) ? ScaleStatus.Stable
            : ScaleStatus.Unknown;
        return ParseResult.Of(new RawReading(value, unit, status, status != ScaleStatus.Unknown, decimals, Kind: kind));
    }

    public void Reset() { }

    private static bool Has(string[] tokens, string value) => tokens.Contains(value, StringComparer.OrdinalIgnoreCase);
}
