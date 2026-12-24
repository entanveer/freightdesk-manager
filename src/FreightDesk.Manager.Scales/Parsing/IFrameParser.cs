using System.Globalization;
using FreightDesk.Manager.Core.Scales;

namespace FreightDesk.Manager.Scales.Parsing;

public enum ParseKind
{
    /// <summary>The frame is not in this parser's format.</summary>
    NoMatch,
    /// <summary>The frame is in this format but carries no weight (e.g. SICS "S I" busy).</summary>
    Ignored,
    /// <summary>The frame is in this format; more frames are needed (NCI weight line before status line).</summary>
    Pending,
    /// <summary>A reading was produced.</summary>
    Reading,
}

public readonly record struct ParseResult(ParseKind Kind, RawReading? Reading = null)
{
    public static readonly ParseResult NoMatch = new(ParseKind.NoMatch);
    public static readonly ParseResult Ignored = new(ParseKind.Ignored);
    public static readonly ParseResult Pending = new(ParseKind.Pending);
    public static ParseResult Of(RawReading reading) => new(ParseKind.Reading, reading);

    public bool IsMatch => Kind != ParseKind.NoMatch;
}

/// <summary>Parses one frame of one scale protocol. Implementations may keep state (NCI); one instance per stream.</summary>
public interface IFrameParser
{
    string Name { get; }
    ParseResult Parse(string frame);
    void Reset();
}

internal static class ParseHelpers
{
    /// <summary>Parses "12.50", "-0.2", "1,25" (decimal comma). Returns decimals = digits after the separator.</summary>
    public static bool TryParseNumber(string text, bool decimalComma, out decimal value, out int decimals)
    {
        value = 0m;
        decimals = 0;
        var t = text.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (t.Length == 0) return false;
        if (decimalComma)
        {
            if (t.Contains('.', StringComparison.Ordinal)) return false; // thousands separators are rejected
            t = t.Replace(',', '.');
        }
        else if (t.Contains(',', StringComparison.Ordinal))
        {
            return false;
        }

        var dot = t.IndexOf('.', StringComparison.Ordinal);
        decimals = dot < 0 ? 0 : t.Length - dot - 1;
        return decimal.TryParse(t, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    public static decimal Pow10(int exp)
    {
        var r = 1m;
        for (var i = 0; i < exp; i++) r *= 10m;
        for (var i = 0; i < -exp; i++) r /= 10m;
        return r;
    }
}
