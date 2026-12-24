using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreightDesk.Manager.Core.Tests;

/// <summary>
/// Faithful ports of the three reply parsers FDO runs on agent output. They must accept
/// every reply the agent sends. Sources (FDO repo, PR 2335 @ 1ee67f7f7):
/// </summary>
public static class FdoParsers
{
    /// <summary>
    /// <c>public/assets/backend/fdo/scale.js</c> <c>fdpm.parse</c>:
    /// <c>.replace(/'/g,'"').replace(/""/g,'"').replace(/\bNone\b/g,'"None"')</c>.
    /// </summary>
    public static JsonElement ScaleJs(string text)
    {
        var t = text.Replace("'", "\"").Replace("\"\"", "\"");
        t = Regex.Replace(t, @"\bNone\b", "\"None\"", RegexOptions.ECMAScript);
        return Parse(t);
    }

    /// <summary>
    /// <c>resources/views/backend/settings/settings.blade.php</c> (split/join replaceAll):
    /// <c>'</c>→<c>"</c>, <c>""</c>→<c>"</c>, remove <c>  ", ", "</c>, <c>None</c>→<c>"None"</c>.
    /// </summary>
    public static JsonElement SettingsPage(string text)
    {
        var t = ReplaceAll(text, "'", "\"");
        t = ReplaceAll(t, "\"\"", "\"");
        t = ReplaceAll(t, "  \", \", \"", "");
        t = ReplaceAll(t, "None", "\"None\"");
        return Parse(t);
    }

    /// <summary><c>resources/views/frontend/printers_demo.blade.php</c>: the settings rules plus <c>False</c>→<c>''</c>.</summary>
    public static JsonElement DemoPage(string text)
    {
        var t = ReplaceAll(text, "'", "\"");
        t = ReplaceAll(t, "\"\"", "\"");
        t = ReplaceAll(t, "  \", \", \"", "");
        t = ReplaceAll(t, "None", "\"None\"");
        t = ReplaceAll(t, "False", "");
        return Parse(t);
    }

    /// <summary>JS <c>string.split(search).join(replace)</c>.</summary>
    private static string ReplaceAll(string s, string search, string replace) => string.Join(replace, s.Split(search));

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    public static IEnumerable<Func<string, JsonElement>> All() => [ScaleJs, SettingsPage, DemoPage];
}
