using System.Globalization;

namespace FreightDesk.Manager.Core.Scales;

public enum WeightUnit { Lb, Kg, Oz, G, Mg, T }

public enum WeightKind { Unknown, Gross, Net, Tare }

/// <summary>Scale status; wire names in <see cref="ScaleStatusNames"/> (plan §4.5).</summary>
public enum ScaleStatus
{
    Unknown,
    Stable,
    Motion,
    Zero,
    UnderZero,
    OverWeight,
    Fault,
    RequiresCalibration,
    RequiresRezero,
}

public static class ScaleStatusNames
{
    public static string ToWire(this ScaleStatus status) => status switch
    {
        ScaleStatus.Stable => "stable",
        ScaleStatus.Motion => "motion",
        ScaleStatus.Zero => "zero",
        ScaleStatus.UnderZero => "under_zero",
        ScaleStatus.OverWeight => "over_weight",
        ScaleStatus.Fault => "fault",
        ScaleStatus.RequiresCalibration => "requires_calibration",
        ScaleStatus.RequiresRezero => "requires_rezero",
        _ => "unknown",
    };

    /// <summary>States in which the weight value must never reach FDO (<c>'weight': None</c>).</summary>
    public static bool HidesWeight(this ScaleStatus status) =>
        status is ScaleStatus.OverWeight or ScaleStatus.Fault or ScaleStatus.RequiresCalibration or ScaleStatus.RequiresRezero;
}

/// <summary>
/// One parsed device frame. <see cref="HasDeviceStatus"/> is true when the protocol carries
/// its own motion/stable information (Toledo/Fairbanks status words, SMA, NCI, SICS).
/// </summary>
public sealed record RawReading(
    decimal Value,
    WeightUnit? Unit,
    ScaleStatus Status,
    bool HasDeviceStatus,
    int Decimals,
    decimal? Resolution = null,
    WeightKind Kind = WeightKind.Unknown)
{
    public static RawReading Condition(ScaleStatus status, WeightUnit? unit = null) =>
        new(0m, unit, status, HasDeviceStatus: true, Decimals: 0);
}

/// <summary>A reading after unit defaulting and stability evaluation.</summary>
public sealed record ScaleReading(
    decimal Value,
    WeightUnit Unit,
    ScaleStatus Status,
    bool Stable,
    int Decimals,
    WeightKind Kind,
    DateTimeOffset At,
    decimal? Resolution);

public static class WeightMath
{
    // Exact definitions (plan §5.5).
    public const decimal KgPerLb = 0.45359237m;
    public const decimal LbPerOz = 0.0625m;

    public static decimal ToKg(decimal value, WeightUnit unit) => unit switch
    {
        WeightUnit.Kg => value,
        WeightUnit.G => value / 1000m,
        WeightUnit.Mg => value / 1_000_000m,
        WeightUnit.T => value * 1000m,
        WeightUnit.Lb => value * KgPerLb,
        WeightUnit.Oz => value * LbPerOz * KgPerLb,
        _ => throw new ArgumentOutOfRangeException(nameof(unit)),
    };

    public static decimal ToLb(decimal value, WeightUnit unit) => unit switch
    {
        WeightUnit.Lb => value,
        WeightUnit.Oz => value * LbPerOz,
        _ => ToKg(value, unit) / KgPerLb,
    };

    public static decimal Convert(decimal value, WeightUnit from, WeightUnit to)
    {
        if (from == to) return value;
        return to switch
        {
            WeightUnit.Lb => ToLb(value, from),
            WeightUnit.Oz => ToLb(value, from) / LbPerOz,
            WeightUnit.Kg => ToKg(value, from),
            WeightUnit.G => ToKg(value, from) * 1000m,
            WeightUnit.Mg => ToKg(value, from) * 1_000_000m,
            WeightUnit.T => ToKg(value, from) / 1000m,
            _ => throw new ArgumentOutOfRangeException(nameof(to)),
        };
    }

    /// <summary>
    /// Maps a reading to what PR 2335 accepts: unit <c>lb</c>, <c>kg</c> or <c>oz</c> only
    /// (scale.js treats any other unit as pounds). g, mg and t are converted to kg with the
    /// precision shifted accordingly, so no digits are invented or lost (plan §4.5 field rules).
    /// </summary>
    public static (string Weight, string Unit) ToFdoWire(decimal value, WeightUnit unit, int decimals)
    {
        decimal v;
        int d;
        string u;
        switch (unit)
        {
            case WeightUnit.Lb: v = value; d = decimals; u = "lb"; break;
            case WeightUnit.Kg: v = value; d = decimals; u = "kg"; break;
            case WeightUnit.Oz: v = value; d = decimals; u = "oz"; break;
            case WeightUnit.G: v = value / 1000m; d = decimals + 3; u = "kg"; break;
            case WeightUnit.Mg: v = value / 1_000_000m; d = decimals + 6; u = "kg"; break;
            case WeightUnit.T: v = value * 1000m; d = Math.Max(0, decimals - 3); u = "kg"; break;
            default: throw new ArgumentOutOfRangeException(nameof(unit));
        }
        return (Format(v, Math.Min(d, 6)), u);
    }

    /// <summary>Invariant, '.' decimal point, no grouping, fixed decimals, never "-0".</summary>
    public static string Format(decimal value, int decimals)
    {
        var rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        if (rounded == 0m) rounded = 0m; // drop the sign of negative zero
        var text = rounded.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return text.StartsWith('-') && rounded == 0m ? text[1..] : text;
    }

    public static string ToWire(this WeightUnit unit) => unit switch
    {
        WeightUnit.Lb => "lb", WeightUnit.Kg => "kg", WeightUnit.Oz => "oz",
        WeightUnit.G => "g", WeightUnit.Mg => "mg", _ => "t",
    };

    /// <summary>Parses unit tokens found in scale output: lb, lbs, #, kg, g, oz, t (case-insensitive).</summary>
    public static WeightUnit? ParseUnit(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        return token.Trim().ToLowerInvariant() switch
        {
            "lb" or "lbs" or "#" or "l" or "pound" or "pounds" => WeightUnit.Lb,
            "kg" or "kgs" or "k" => WeightUnit.Kg,
            "g" or "gr" or "gram" or "grams" => WeightUnit.G,
            "oz" or "ozs" => WeightUnit.Oz,
            "mg" => WeightUnit.Mg,
            "t" => WeightUnit.T,
            _ => null,
        };
    }
}
