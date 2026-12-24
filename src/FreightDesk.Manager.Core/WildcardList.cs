using System.Text.RegularExpressions;

namespace FreightDesk.Manager.Core;

/// <summary>
/// Case-insensitive allowlist matching with <c>*</c> wildcards for origins and host names, e.g.
/// <c>https://*.freightdesk.online</c>, <c>https://freightdesk.eniture-dev*.com</c>, <c>http://localhost:*</c>.
/// A leading <c>*.</c> matches one or more subdomains. Any other <c>*</c> stays inside its part of the name, so
/// <c>eniture-dev*.com</c> does not match <c>eniture-dev.example.com</c>. Neither can cross a scheme, path or "@".
/// </summary>
public static class WildcardList
{
    public static bool Matches(IEnumerable<string> patterns, string value)
    {
        var v = value.Trim().TrimEnd('/');
        foreach (var raw in patterns)
        {
            var p = raw.Trim().TrimEnd('/');
            if (p.Length == 0) continue;
            if (!p.Contains('*'))
            {
                if (string.Equals(p, v, StringComparison.OrdinalIgnoreCase)) return true;
                continue;
            }
            var regex = "^" + Regex.Replace(Regex.Escape(p), @"(?<=^|/)\\\*\\\.|\\\*", m => m.Length > 2 ? @"([A-Za-z0-9-]+\.)+" : "[A-Za-z0-9-]*") + "$";
            if (Regex.IsMatch(v, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50))) return true;
        }
        return false;
    }
}
