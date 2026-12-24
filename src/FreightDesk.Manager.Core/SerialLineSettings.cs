using System.Globalization;

namespace FreightDesk.Manager.Core;

public enum SerialParity { None, Odd, Even, Mark, Space }

public enum SerialStopBits { One, OnePointFive, Two }

/// <summary>Serial line settings: baud, data bits, parity, stop bits.</summary>
public sealed record SerialLineSettings(int Baud, int DataBits, SerialParity Parity, SerialStopBits StopBits)
{
    public static readonly SerialLineSettings Default9600_8N1 = new(9600, 8, SerialParity.None, SerialStopBits.One);

    public static readonly int[] AllowedBaudRates = [1200, 2400, 4800, 9600, 14400, 19200, 38400, 57600, 115200];

    /// <summary>
    /// Parses the line-setting fields of a <c>read_weight</c> frame. Missing fields fall back
    /// to 9600 8N1. PR 2335 sends parity as <c>N</c>/<c>O</c>/<c>E</c>, or the literal
    /// <c>None</c> when the user saved no serial settings (scale.js <c>s.parity || 'None'</c>).
    /// </summary>
    public static bool TryParse(string? baud, string? dataBits, string? parity, string? stopBits,
        out SerialLineSettings settings, out string? error)
    {
        settings = Default9600_8N1;
        error = null;

        var b = Default9600_8N1.Baud;
        if (!string.IsNullOrWhiteSpace(baud) &&
            (!int.TryParse(baud.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out b) || !AllowedBaudRates.Contains(b)))
        {
            error = $"invalid baud '{baud}'";
            return false;
        }

        var d = Default9600_8N1.DataBits;
        if (!string.IsNullOrWhiteSpace(dataBits) &&
            (!int.TryParse(dataBits.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out d) || d is not (7 or 8)))
        {
            error = $"invalid data bits '{dataBits}'";
            return false;
        }

        var p = SerialParity.None;
        if (!string.IsNullOrWhiteSpace(parity))
        {
            var value = parity.Trim().ToUpperInvariant();
            p = value switch
            {
                "N" or "NONE" => SerialParity.None,
                "O" or "ODD" => SerialParity.Odd,
                "E" or "EVEN" => SerialParity.Even,
                "M" or "MARK" => SerialParity.Mark,
                "S" or "SPACE" => SerialParity.Space,
                _ => (SerialParity)(-1),
            };
            if ((int)p < 0)
            {
                error = $"invalid parity '{parity}'";
                return false;
            }
        }

        var s = SerialStopBits.One;
        if (!string.IsNullOrWhiteSpace(stopBits))
        {
            switch (stopBits.Trim())
            {
                case "1": s = SerialStopBits.One; break;
                case "1.5": s = SerialStopBits.OnePointFive; break;
                case "2": s = SerialStopBits.Two; break;
                default:
                    error = $"invalid stop bits '{stopBits}'";
                    return false;
            }
        }

        settings = new SerialLineSettings(b, d, p, s);
        return true;
    }

    public override string ToString()
    {
        var parity = Parity switch
        {
            SerialParity.None => "N", SerialParity.Odd => "O", SerialParity.Even => "E",
            SerialParity.Mark => "M", _ => "S",
        };
        var stop = StopBits switch { SerialStopBits.One => "1", SerialStopBits.OnePointFive => "1.5", _ => "2" };
        return string.Create(CultureInfo.InvariantCulture, $"{Baud} {DataBits}{parity}{stop}");
    }
}
