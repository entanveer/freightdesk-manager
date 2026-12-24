using System.Collections;
using System.Globalization;
using System.Text;

namespace FreightDesk.Manager.Core.V0;

/// <summary>
/// Ordered Python-style dict. Keys keep insertion order, which FDO relies on
/// (PR 2335 takes the first entry of a <c>scales</c> reply).
/// </summary>
public sealed class PyDict : IEnumerable<KeyValuePair<string, object?>>
{
    private readonly List<KeyValuePair<string, object?>> _items = new();

    public PyDict Add(string key, object? value)
    {
        _items.Add(new(key, value));
        return this;
    }

    public int Count => _items.Count;

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => _items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Encoder for v0 replies: a Python-repr-like dict string, e.g.
/// <c>{'command': 'print', 'data': 'File Successfully Printed'}</c> (plan §1.6, §4.2).
/// </summary>
/// <remarks>
/// FDO parses replies by rewriting quotes and then calling <c>JSON.parse</c>. scale.js (PR 2335)
/// does <c>'</c> to <c>"</c>, <c>""</c> to <c>"</c>, and whole-word <c>None</c> to <c>"None"</c>.
/// settings.blade.php and printers_demo.blade.php do the same with plain substring replacement,
/// and the demo page also deletes every <c>False</c>. Strings are escaped so that every one of
/// these rewrites yields valid JSON that decodes back to the original value. The escapes are
/// JSON unicode escapes (backslash, <c>u</c>, four hex digits), which none of the rewrites touch:
/// <list type="bullet">
/// <item>Backslash becomes a doubled backslash (valid JSON; fixes <c>\\server\queue</c> printers).</item>
/// <item>Single quote becomes the U+0027 escape. A Python-style backslash-quote would turn into
/// backslash-quote-quote when the quote is the last character, and the <c>""</c> rule would then
/// eat the closing quote.</item>
/// <item>Double quote becomes the U+0022 escape, so it cannot end the JSON string early.</item>
/// <item>The N of <c>None</c> becomes the U+004E escape, so no <c>None</c> rule can inject quotes
/// into a string (printer "None Printer"). The F of <c>False</c> becomes U+0046 for the demo page.</item>
/// <item>Control characters become U+00XX escapes.</item>
/// <item>An empty string is emitted as <c>None</c>: <c>''</c> becomes <c>""</c>, which the
/// <c>""</c> rule collapses to a lone quote, breaking the whole frame.</item>
/// </list>
/// Ordinary strings (letters, digits, spaces, URL characters) are byte-identical to the
/// Electron 1.0.0 <c>toPythonStr</c> output.
/// </remarks>
public static class PyRepr
{
    private const char Backslash = '\\';

    public static string Encode(object? value)
    {
        var sb = new StringBuilder(128);
        Write(sb, value);
        return sb.ToString();
    }

    public static void Write(StringBuilder sb, object? value)
    {
        switch (value)
        {
            case null:
                sb.Append("None");
                break;
            case string s:
                WriteString(sb, s);
                break;
            case bool b:
                sb.Append(b ? "True" : "False");
                break;
            case int or long or short or byte or uint or ulong:
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
            case decimal d:
                sb.Append(d.ToString(CultureInfo.InvariantCulture));
                break;
            case double or float:
                sb.Append(Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture));
                break;
            case PyDict dict:
                WriteDict(sb, dict);
                break;
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                WriteDict(sb, pairs);
                break;
            case IEnumerable seq:
                sb.Append('[');
                var first = true;
                foreach (var item in seq)
                {
                    if (!first) sb.Append(", ");
                    first = false;
                    Write(sb, item);
                }
                sb.Append(']');
                break;
            default:
                WriteString(sb, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
                break;
        }
    }

    private static void WriteDict(StringBuilder sb, IEnumerable<KeyValuePair<string, object?>> pairs)
    {
        sb.Append('{');
        var first = true;
        foreach (var (key, val) in pairs)
        {
            if (!first) sb.Append(", ");
            first = false;
            WriteString(sb, key);
            sb.Append(": ");
            Write(sb, val);
        }
        sb.Append('}');
    }

    private static void WriteString(StringBuilder sb, string s)
    {
        if (s.Length == 0)
        {
            sb.Append("None");
            return;
        }

        sb.Append('\'');
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == Backslash)
                sb.Append(Backslash).Append(Backslash);
            else if (c is '\'' or '"' || c < 0x20 || c == 0x7F)
                AppendUnicodeEscape(sb, c);
            else if ((c == 'N' && IsAt(s, i, "None")) || (c == 'F' && IsAt(s, i, "False")))
                AppendUnicodeEscape(sb, c);
            else
                sb.Append(c);
        }
        sb.Append('\'');
    }

    /// <summary>
    /// Turns an encoded v0 reply back into JSON for local clients (the tray). Unlike FDO's text rewrites
    /// this only touches quotes and <c>None</c>/<c>True</c>/<c>False</c> outside strings, so any
    /// string the encoder wrote decodes to its original value.
    /// </summary>
    public static string ToJson(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var sb = new StringBuilder(reply.Length + 16);
        var inString = false;
        for (var i = 0; i < reply.Length; i++)
        {
            var c = reply[i];
            if (inString)
            {
                if (c == Backslash && i + 1 < reply.Length)
                {
                    sb.Append(c).Append(reply[++i]);
                }
                else if (c == '\'')
                {
                    sb.Append('"');
                    inString = false;
                }
                else
                {
                    sb.Append(c);
                }
            }
            else if (c == '\'')
            {
                sb.Append('"');
                inString = true;
            }
            else if (IsWord(reply, i, "None"))
            {
                sb.Append("null");
                i += 3;
            }
            else if (IsWord(reply, i, "True"))
            {
                sb.Append("true");
                i += 3;
            }
            else if (IsWord(reply, i, "False"))
            {
                sb.Append("false");
                i += 4;
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    private static bool IsWord(string s, int i, string word) =>
        IsAt(s, i, word) && (i + word.Length == s.Length || !char.IsLetterOrDigit(s[i + word.Length]));

    private static void AppendUnicodeEscape(StringBuilder sb, char c) =>
        sb.Append(Backslash).Append('u').Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));

    private static bool IsAt(string s, int i, string word) =>
        i + word.Length <= s.Length && string.CompareOrdinal(s, i, word, 0, word.Length) == 0;
}
