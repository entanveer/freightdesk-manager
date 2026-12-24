using System.Globalization;
using System.Text;
using FreightDesk.Manager.Core;
using FreightDesk.Manager.Core.Scales;

namespace FreightDesk.Manager.Scales;

/// <summary>The <c>scales</c> block of settings.json (plan §3.2). No HID block in v1 (D4′).</summary>
public sealed class ScalesOptions
{
    public const string Section = "scales";

    public AutoDetectOptions AutoDetect { get; set; } = new();
    public List<SerialScaleConfig> Serial { get; set; } = new();
    public string? DefaultScaleId { get; set; }
    public StabilityOptions Stability { get; set; } = new();

    /// <summary>Port is kept open this long after the last <c>read_weight</c> (plan §4.6 rule 4).</summary>
    public int IdleCloseSeconds { get; set; } = 30;

    /// <summary>Polling and continuous reading stay active while requests arrived within this window.</summary>
    public int DemandWindowMs { get; set; } = 2000;

    /// <summary>A cached reading older than this is answered with SCALE_TIMEOUT.</summary>
    public int StaleReadingMs { get; set; } = 2000;

    public int InventoryPollSeconds { get; set; } = 3;

    /// <summary>
    /// Present COM ports whose Device Manager name contains one of these (case-insensitive) are always in the
    /// <c>scales</c> reply, like printers, even before any weight data arrives. Default lists the com0com test
    /// port "FreightDesk Virtual Scale (COM21)".
    /// </summary>
    public List<string> AlwaysListPortsNamed { get; set; } = ["Virtual Scale"];

    /// <summary>
    /// COM ports whose Device Manager name contains one of these are never listed or auto-detected (read_weight on
    /// them still works). Default hides the simulator end of the com0com pair, "FreightDesk Scale Simulator (COM20)".
    /// </summary>
    public List<string> HidePortsNamed { get; set; } = ["Scale Simulator"];
}

public sealed class AutoDetectOptions
{
    /// <summary>Listen read-only on new free COM ports for continuous output.</summary>
    public bool SerialPassive { get; set; } = true;

    /// <summary><c>never</c> | <c>onUserRequest</c> | <c>onArrival</c> (tray-driven, plan §5.3).</summary>
    public string SerialActiveProbe { get; set; } = "onUserRequest";
}

/// <summary>A tray-confirmed serial scale. Its line settings win over the ones in a <c>read_weight</c> frame (§4.6 rule 5).</summary>
public sealed class SerialScaleConfig
{
    public string? Id { get; set; }
    public string Port { get; set; } = "";
    public string? Name { get; set; }
    public int Baud { get; set; } = 9600;
    public string Parity { get; set; } = "None";
    public int DataBits { get; set; } = 8;
    public string StopBits { get; set; } = "One";
    public bool Dtr { get; set; }
    public bool Rts { get; set; }

    /// <summary>A <see cref="ScaleProtocols"/> name. <c>auto</c> listens, then polls with <c>W\r</c>.</summary>
    public string Protocol { get; set; } = ScaleProtocols.Auto;

    /// <summary>Overrides the preset's request. Escapes: <c>\r</c>, <c>\n</c>, <c>\t</c>, <c>\xNN</c>. Empty = no request.</summary>
    public string? PollCommand { get; set; }
    public int PollMs { get; set; } = 250;
    public string Unit { get; set; } = "lb";
    public bool DecimalComma { get; set; }
    public string? Regex { get; set; }
    public string Prefer { get; set; } = "gross";
    public decimal? Resolution { get; set; }
    public StabilityOptions? Stability { get; set; }

    public string EffectiveId => string.IsNullOrWhiteSpace(Id) ? PortNames.Normalize(Port) : Id!;

    public SerialLineSettings ToLineSettings()
    {
        var parity = Parity.Length > 0 ? Parity[..1] : "N";
        var stop = StopBits.ToUpperInvariant() switch { "ONE" or "1" => "1", "ONEPOINTFIVE" or "1.5" => "1.5", "TWO" or "2" => "2", _ => StopBits };
        if (!SerialLineSettings.TryParse(Baud.ToString(CultureInfo.InvariantCulture), DataBits.ToString(CultureInfo.InvariantCulture), parity, stop, out var line, out var error))
            throw new InvalidOperationException($"Invalid serial settings for {Port}: {error}");
        return line;
    }

    public WeightUnit DefaultUnit => WeightMath.ParseUnit(Unit) ?? WeightUnit.Lb;
}

public static class PortNames
{
    /// <summary><c>\\.\com4</c> → <c>COM4</c>.</summary>
    public static string Normalize(string port)
    {
        var p = port.Trim();
        if (p.StartsWith(@"\\.\", StringComparison.Ordinal)) p = p[4..];
        return p.ToUpperInvariant();
    }

    public static bool IsComPort(string port) =>
        port.Length > 3 && port.StartsWith("COM", StringComparison.Ordinal) && port[3..].All(char.IsAsciiDigit);
}

public static class EscapedBytes
{
    /// <summary>Decodes <c>W\r</c>, <c>SI\r\n</c>, <c>\x05</c> into bytes.</summary>
    public static byte[] Decode(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var bytes = new List<byte>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                var n = text[i + 1];
                switch (n)
                {
                    case 'r': bytes.Add(0x0D); i++; continue;
                    case 'n': bytes.Add(0x0A); i++; continue;
                    case 't': bytes.Add(0x09); i++; continue;
                    case '\\': bytes.Add((byte)'\\'); i++; continue;
                    case 'x' when i + 3 < text.Length &&
                                  byte.TryParse(text.AsSpan(i + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex):
                        bytes.Add(hex);
                        i += 3;
                        continue;
                }
            }
            if (c > 0xFF) throw new FormatException("Poll commands must be ASCII/Latin-1.");
            bytes.Add((byte)c);
        }
        return bytes.ToArray();
    }

    public static string Describe(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder();
        foreach (var b in data)
        {
            sb.Append(b switch
            {
                0x0D => @"\r", 0x0A => @"\n", 0x09 => @"\t",
                < 0x20 or >= 0x7F => $@"\x{b:X2}",
                _ => ((char)b).ToString(),
            });
        }
        return sb.ToString();
    }
}
