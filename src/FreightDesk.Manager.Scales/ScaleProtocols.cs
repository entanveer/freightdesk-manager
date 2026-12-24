using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Scales.Parsing;

namespace FreightDesk.Manager.Scales;

/// <summary>
/// Protocol presets (plan §5.3). Every preset is a parser plus an optional read-only request.
/// The agent never sends zero, tare, print or configuration commands.
/// </summary>
public static class ScaleProtocols
{
    public const string Auto = "auto";
    public const string ContinuousToledo = "continuous-toledo";
    public const string Fairbanks = "fairbanks";
    public const string ContinuousGeneric = "continuous-generic";
    public const string SmaPoll = "sma-poll";
    public const string NciPoll = "nci-poll";
    public const string Sics = "sics";
    public const string Regex = "regex";

    public static readonly string[] All = [Auto, ContinuousToledo, Fairbanks, ContinuousGeneric, SmaPoll, NciPoll, Sics, Regex];

    /// <summary>The read-only requests the agent may ever write to a port.</summary>
    public static readonly byte[] PollW = "W\r"u8.ToArray();
    public static readonly byte[] PollSicsImmediate = "SI\r\n"u8.ToArray();
    public static readonly byte[] PollEnq = [0x05];
    public static readonly byte[] PollCr = [0x0D];

    public sealed record Preset(string Name, string Description, byte[] DefaultRequest, Func<SerialScaleConfig?, IFrameParser> CreateParser);

    public static Preset Get(string name) => name switch
    {
        ContinuousToledo => new(name, "Mettler Toledo continuous (status words)", [], _ => new StatusWordParser()),

        // Fairbanks indicators (FB2550, FB3000 family, Intalogix) offer FAIRBANKS, Toledo, Cardinal,
        // Weightronix, Condec and SMA output (manual 51303 §4.4.1). The FAIRBANKS and Toledo formats share
        // the status-word layout; the others are covered by the SMA and generic parsers. Continuous by default;
        // in demand mode the indicator answers a CR, which the auto-mode "W\r" request also ends with.
        Fairbanks => new(name, "Fairbanks indicator (FAIRBANKS/Toledo, SMA, Cardinal, Condec, Weightronix)", [],
            c => new CompositeParser(name, new StatusWordParser(), new SmaParser(), new GenericParser(GenericOptions(c)))),

        ContinuousGeneric => new(name, "Generic continuous text (e.g. ST,GS,+0012.50lb)", [], c => new GenericParser(GenericOptions(c))),
        SmaPoll => new(name, "SMA poll (W\\r)", PollW, _ => new SmaParser()),
        NciPoll => new(name, "NCI / Brecknell poll (W\\r)", PollW, _ => new NciParser()),
        Sics => new(name, "Mettler Toledo SICS (SI)", PollSicsImmediate, _ => new SicsParser()),
        Regex => new(name, "Custom regular expression", [], c => new RegexParser(new RegexParserOptions
        {
            Pattern = c?.Regex ?? throw new InvalidOperationException("The regex preset needs a pattern."),
            DecimalComma = c.DecimalComma,
        })),
        _ => throw new ArgumentException($"Unknown scale protocol '{name}'.", nameof(name)),
    };

    /// <summary>Parsers tried while listening passively (nothing written): continuous formats only.</summary>
    public static IFrameParser CreatePassiveParser(SerialScaleConfig? c = null) =>
        new CompositeParser("auto-passive", new StatusWordParser(), new SicsParser(), new SmaParser(), new GenericParser(GenericOptions(c)));

    /// <summary>Parsers tried after sending <c>W\r</c> (§4.6 rule 6).</summary>
    public static IFrameParser CreatePolledParser(SerialScaleConfig? c = null) =>
        new CompositeParser("auto-poll", new SmaParser(), new NciParser(), new StatusWordParser(), new GenericParser(GenericOptions(c)));

    private static GenericParserOptions GenericOptions(SerialScaleConfig? c) => new()
    {
        DecimalComma = c?.DecimalComma ?? false,
        Prefer = (c?.Prefer ?? "gross").Equals("net", StringComparison.OrdinalIgnoreCase) ? WeightKind.Net : WeightKind.Gross,
    };
}
