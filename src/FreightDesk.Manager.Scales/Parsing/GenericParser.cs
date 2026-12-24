using System.Text.RegularExpressions;
using FreightDesk.Manager.Core.Scales;

namespace FreightDesk.Manager.Scales.Parsing;

public sealed class GenericParserOptions
{
    public bool DecimalComma { get; set; }

    /// <summary>Which weight to report when a frame carries several (plan §5.3: default gross).</summary>
    public WeightKind Prefer { get; set; } = WeightKind.Gross;
}

/// <summary>
/// Token-based parser for human-readable weight lines (plan §5.3 <c>continuous-generic</c>):
/// <c>ST,GS,+0012.50lb</c>, <c>   12.5 lb G</c>, Cardinal 738 <c>+001250M lb G</c>,
/// Weightronix <c> G  12.50 lb</c>, Condec <c>  1250.0LGM</c>, multi-value lines such as
/// <c>G 1250 lb T 50 lb N 1200 lb</c>.
/// </summary>
/// <remarks>
/// A number takes a unit or kind tag that follows it; a kind tag that comes before any untagged
/// number applies to the next number. With several numbers, the preferred kind wins, then gross,
/// then the first number that is not tare (fixes "first number wins", plan §1.9 #11).
/// Status tokens (M/MO/D/US motion, ST stable, O/OL over, UL under) set a device status;
/// without them stability is left to the software filter.
/// </remarks>
public sealed partial class GenericParser : IFrameParser
{
    private readonly GenericParserOptions _options;

    public GenericParser(GenericParserOptions? options = null) => _options = options ?? new GenericParserOptions();

    public string Name => "generic";

    [GeneratedRegex(@"(?<num>[-+]?\d+(?:\.\d+)?)|(?<word>[A-Za-z#]+)", RegexOptions.CultureInvariant)]
    private static partial Regex TokensDot();

    [GeneratedRegex(@"(?<num>[-+]?\d+(?:,\d+)?)|(?<word>[A-Za-z#]+)", RegexOptions.CultureInvariant)]
    private static partial Regex TokensComma();

    private sealed class Candidate
    {
        public decimal Value;
        public int Decimals;
        public WeightUnit? Unit;
        public WeightKind? Kind;
    }

    private enum Flag { None, Motion, Stable, Over, Under }

    public ParseResult Parse(string frame)
    {
        var line = frame.Trim();
        if (line.Length == 0 || line.Length > 120) return ParseResult.NoMatch;

        var candidates = new List<Candidate>(3);
        WeightKind? pendingKind = null;
        var flag = Flag.None;
        var unknownWords = 0;

        var tokens = (_options.DecimalComma ? TokensComma() : TokensDot()).Matches(line);
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Groups["num"].Success)
            {
                var text = t.Value;
                if (!ParseHelpers.TryParseNumber(text, _options.DecimalComma, out var value, out var decimals))
                    return ParseResult.NoMatch;
                var c = new Candidate { Value = value, Decimals = decimals, Kind = pendingKind };
                pendingKind = null;
                candidates.Add(c);
                if (candidates.Count > 4) return ParseResult.NoMatch;
                continue;
            }

            var word = t.Groups["word"].Value;
            var last = candidates.Count > 0 ? candidates[^1] : null;
            var attached = last is not null && t.Index > 0 && char.IsDigit(line[t.Index - 1]);
            if (!ApplyWord(word, last, attached, ref pendingKind, ref flag))
            {
                if (!TryApplyGlued(word, last, ref pendingKind, ref flag))
                    unknownWords++;
            }
        }

        if (candidates.Count == 0 || unknownWords > 2) return ParseResult.NoMatch;

        var chosen = candidates.FirstOrDefault(c => c.Kind == _options.Prefer)
                     ?? candidates.FirstOrDefault(c => c.Kind == WeightKind.Gross)
                     ?? candidates.FirstOrDefault(c => c.Kind != WeightKind.Tare);
        if (chosen is null) return ParseResult.NoMatch;

        var unit = chosen.Unit ?? candidates.Select(c => c.Unit).FirstOrDefault(u => u is not null);
        var kind = chosen.Kind ?? WeightKind.Unknown;

        return flag switch
        {
            Flag.Over => ParseResult.Of(RawReading.Condition(ScaleStatus.OverWeight, unit)),
            Flag.Under => ParseResult.Of(new RawReading(-Math.Abs(chosen.Value), unit, ScaleStatus.UnderZero, true, chosen.Decimals, Kind: kind)),
            Flag.Motion => ParseResult.Of(new RawReading(chosen.Value, unit, ScaleStatus.Motion, true, chosen.Decimals, Kind: kind)),
            Flag.Stable => ParseResult.Of(new RawReading(chosen.Value, unit, ScaleStatus.Stable, true, chosen.Decimals, Kind: kind)),
            _ => ParseResult.Of(new RawReading(chosen.Value, unit, ScaleStatus.Unknown, false, chosen.Decimals, Kind: kind)),
        };
    }

    public void Reset() { }

    private static bool ApplyWord(string word, Candidate? last, bool attached, ref WeightKind? pendingKind, ref Flag flag)
    {
        // Case matters for single letters: G = gross, g = gram; T = tare, t = ton; m/o = Weightronix motion/overload.
        switch (word)
        {
            case "g" or "t" or "mg":
                return SetUnit(last, WeightMath.ParseUnit(word));
            case "m" or "M" or "MO" or "MOT" or "MOTION" or "D" or "DY" or "US":
                flag = flag == Flag.Over ? flag : Flag.Motion;
                return true;
            case "o" or "O" or "OL" or "OVER" or "OVERLOAD":
                flag = Flag.Over;
                return true;
            case "UL" or "UNDER":
                if (flag != Flag.Over) flag = Flag.Under;
                return true;
            case "ST" or "S":
                if (flag == Flag.None) flag = Flag.Stable;
                return true;
        }

        var upper = word.ToUpperInvariant();
        switch (upper)
        {
            case "LB" or "LBS" or "#" or "KG" or "KGS" or "OZ":
                return SetUnit(last, WeightMath.ParseUnit(upper));
            case "G" or "GR" or "GS" or "GROSS" or "B" or "BR":
                SetKind(WeightKind.Gross, last, ref pendingKind);
                return true;
            case "N" or "NT" or "NET":
                SetKind(WeightKind.Net, last, ref pendingKind);
                return true;
            case "T" or "TR" or "TARE" or "PT":
                SetKind(WeightKind.Tare, last, ref pendingKind);
                return true;
            case "L" when attached:
                return SetUnit(last, WeightUnit.Lb);
            case "K" when attached:
                return SetUnit(last, WeightUnit.Kg);
        }
        return false;
    }

    /// <summary>Splits glued flags such as Condec "LGM" (lb, gross, motion) or "lbG".</summary>
    private static bool TryApplyGlued(string word, Candidate? last, ref WeightKind? pendingKind, ref Flag flag)
    {
        if (word.Length is < 2 or > 5 || last is null) return false;
        var rest = word;
        var parts = new List<string>();
        while (rest.Length > 0)
        {
            var piece = new[] { "lbs", "lb", "LB", "kg", "KG", "oz", "OZ", "L", "K", "G", "N", "M", "O" }
                .FirstOrDefault(p => rest.StartsWith(p, StringComparison.Ordinal));
            if (piece is null) return false;
            parts.Add(piece);
            rest = rest[piece.Length..];
        }

        foreach (var p in parts)
            ApplyWord(p, last, attached: true, ref pendingKind, ref flag);
        return true;
    }

    private static bool SetUnit(Candidate? last, WeightUnit? unit)
    {
        if (last is null || unit is null) return unit is not null;
        last.Unit ??= unit;
        return true;
    }

    private static void SetKind(WeightKind kind, Candidate? last, ref WeightKind? pendingKind)
    {
        if (last is not null && last.Kind is null && pendingKind is null)
            last.Kind = kind;
        else
            pendingKind = kind;
    }
}
