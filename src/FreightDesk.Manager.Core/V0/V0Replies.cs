using FreightDesk.Manager.Core.Scales;

namespace FreightDesk.Manager.Core.V0;

/// <summary>Error codes carried in the additive <c>'error'</c> field of v0 scale replies (plan §4.5).</summary>
public static class ScaleErrorCodes
{
    public const string BadRequest = "BAD_REQUEST";
    public const string NotFound = "SCALE_NOT_FOUND";
    public const string Busy = "SCALE_BUSY";
    public const string Disconnected = "SCALE_DISCONNECTED";
    public const string Connecting = "SCALE_CONNECTING";
    public const string Timeout = "SCALE_TIMEOUT";
    public const string SettingsConflict = "SETTINGS_CONFLICT";
    public const string UnsupportedUnit = "UNSUPPORTED_UNIT";
    public const string ParserMismatch = "PARSER_MISMATCH";
    public const string Internal = "INTERNAL";
}

/// <summary>One entry of the <c>scales</c> reply.</summary>
public sealed record ScaleListEntry(string Port, string Description, bool IsDefault, string Type = "serial");

/// <summary>Builders for every v0 reply the agent sends (plan §4.2, §4.5). One encoder, one place.</summary>
public static class V0Replies
{
    public const string PrintSuccessText = "File Successfully Printed";
    public const string PrintFailureText = "print command executed";

    public static string NoData(string command) =>
        PyRepr.Encode(new PyDict().Add("command", command).Add("data", null));

    /// <summary><c>{'command': 'loadprinters', 'data': {'P1': 'P1', …}}</c> (Electron shape; FDO reads keys only).</summary>
    public static string LoadPrinters(IEnumerable<string> printerNames)
    {
        var data = new PyDict();
        foreach (var name in printerNames.Where(n => n.Length > 0).Distinct(StringComparer.Ordinal))
            data.Add(name, name);
        return PyRepr.Encode(new PyDict().Add("command", "loadprinters").Add("data", data));
    }

    public static string Print(bool success) =>
        PyRepr.Encode(new PyDict().Add("command", "print").Add("data", success ? PrintSuccessText : PrintFailureText));

    public static string Stock(IEnumerable<string>? paperNames) =>
        PyRepr.Encode(new PyDict().Add("command", "stock").Add("data", paperNames?.Where(p => p.Length > 0).ToList()));

    /// <summary>Electron's reply to an internal error.</summary>
    public static string Internal() => PyRepr.Encode(new PyDict().Add("command", "page"));

    /// <summary>
    /// <c>scales</c> reply. An empty list is <c>'data': None</c>, never <c>{}</c>: PR 2335 leaves
    /// its status unchanged on an empty dict.
    /// </summary>
    public static string Scales(IReadOnlyList<ScaleListEntry> scales)
    {
        if (scales.Count == 0)
            return NoData("scales");

        var data = new PyDict();
        foreach (var s in scales)
        {
            data.Add(s.Port, new PyDict()
                .Add("port", s.Port)
                .Add("description", SanitizeDescription(s.Description, s.Port))
                .Add("type", s.Type)
                .Add("default", s.IsDefault ? "yes" : "no"));
        }
        return PyRepr.Encode(new PyDict().Add("command", "scales").Add("data", data));
    }

    /// <summary>
    /// <c>read_weight</c> reply for a reading. Fault, over-capacity, calibration and re-zero
    /// states send <c>'weight': None</c>, so the page can never capture them.
    /// </summary>
    public static string ReadWeight(ScaleReading reading, string port)
    {
        object? weight;
        string unit;
        if (reading.Status.HidesWeight())
        {
            weight = null;
            unit = reading.Unit switch { WeightUnit.Kg or WeightUnit.G or WeightUnit.Mg or WeightUnit.T => "kg", WeightUnit.Oz => "oz", _ => "lb" };
        }
        else
        {
            (var w, unit) = WeightMath.ToFdoWire(reading.Value, reading.Unit, reading.Decimals);
            weight = w;
        }

        var data = new PyDict()
            .Add("weight", weight)
            .Add("unit", unit)
            .Add("stable", reading.Stable ? "true" : "false")
            .Add("status", reading.Status.ToWire())
            .Add("port", port);
        return PyRepr.Encode(new PyDict().Add("command", "read_weight").Add("data", data));
    }

    public static string ReadWeightError(string errorCode) =>
        PyRepr.Encode(new PyDict().Add("command", "read_weight").Add("data", null).Add("error", errorCode));

    /// <summary>1–80 chars, without <c>'</c>, <c>"</c> or <c>\</c>; never empty.</summary>
    public static string SanitizeDescription(string? description, string port)
    {
        var cleaned = new string((description ?? string.Empty)
            .Where(c => c is not ('\'' or '"' or '\\') && !char.IsControl(c)).ToArray()).Trim();
        if (cleaned.Length > 80) cleaned = cleaned[..80].TrimEnd();
        if (cleaned.Length == 0)
            cleaned = port.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ? $"Serial scale ({port})" : "USB scale";
        return cleaned;
    }
}
