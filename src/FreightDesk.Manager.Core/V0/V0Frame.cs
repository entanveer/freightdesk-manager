namespace FreightDesk.Manager.Core.V0;

/// <summary>
/// A legacy text frame, as produced by <c>WebSocket.send(array)</c> on FDO pages
/// (<c>Array.prototype.toString</c>, comma-joined, no escaping). Plan §1.5.1, §1.6.
/// </summary>
public sealed class V0Frame
{
    private V0Frame(string raw, string command, string[] args)
    {
        Raw = raw;
        Command = command;
        Args = args;
    }

    public string Raw { get; }

    /// <summary>First field, trimmed. Empty for an empty frame.</summary>
    public string Command { get; }

    /// <summary>Fields after the command, untrimmed (empty fields are significant).</summary>
    public IReadOnlyList<string> Args { get; }

    public static V0Frame Parse(string? text)
    {
        text ??= string.Empty;
        var fields = text.Split(',');
        var command = fields[0].Trim();
        return new V0Frame(text, command, fields.Length > 1 ? fields[1..] : Array.Empty<string>());
    }

    public string Arg(int index) => index < Args.Count ? Args[index] : string.Empty;
}

/// <summary>
/// <c>print,&lt;printer&gt;,&lt;paper&gt;,&lt;url1::url2…&gt;,&lt;labelType&gt;</c>.
/// </summary>
public sealed record V0PrintRequest(string Printer, string Paper, IReadOnlyList<string> Urls, string LabelType)
{
    /// <summary>
    /// Parses a <c>print</c> frame. FDO always sends exactly five fields; an empty paper
    /// means "printer default". If a URL itself contains commas (legal in a query string),
    /// the extra middle fields are re-joined into the URL field, because the printer is
    /// always field 1 and the label type is always the last field.
    /// </summary>
    public static bool TryParse(V0Frame frame, out V0PrintRequest? request)
    {
        request = null;
        if (!string.Equals(frame.Command, "print", StringComparison.Ordinal) || frame.Args.Count < 4)
            return false;

        var printer = frame.Args[0].Trim();
        var paper = frame.Args[1].Trim();
        var labelType = frame.Args[^1].Trim();
        var urlField = string.Join(',', frame.Args.Skip(2).Take(frame.Args.Count - 3));
        var urls = urlField.Split("::", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (printer.Length == 0 || urls.Length == 0)
            return false;

        request = new V0PrintRequest(printer, paper, urls, labelType);
        return true;
    }
}

/// <summary>
/// PR 2335 <c>read_weight,&lt;port&gt;,&lt;baud&gt;,&lt;dataBits&gt;,&lt;parity&gt;,&lt;stopBits&gt;</c> (plan §4.5).
/// </summary>
public sealed record V0ReadWeightRequest(string Port, SerialLineSettings Line)
{
    public static V0ReadWeightRequest? TryParse(V0Frame frame, out string? error)
    {
        error = null;
        var port = frame.Arg(0).Trim();
        if (port.Length == 0)
        {
            error = "missing port";
            return null;
        }

        if (!SerialLineSettings.TryParse(frame.Arg(1), frame.Arg(2), frame.Arg(3), frame.Arg(4), out var line, out error))
            return null;

        return new V0ReadWeightRequest(port, line);
    }
}
