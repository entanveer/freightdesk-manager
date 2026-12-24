namespace FreightDesk.Manager.Printing;

/// <summary>
/// Maps the printer name FDO sends to an installed printer (plan §3.6.8, Electron rules):
/// exact match first, then trimmed, <c>_</c>↔space and case-insensitive, then whitespace-insensitive.
/// </summary>
public static class PrinterNameResolver
{
    public static string? Resolve(string requested, IReadOnlyList<string> installed)
    {
        if (string.IsNullOrWhiteSpace(requested)) return null;

        foreach (var p in installed)
            if (string.Equals(p, requested, StringComparison.Ordinal)) return p;

        var key = Normalize(requested);
        foreach (var p in installed)
            if (string.Equals(Normalize(p), key, StringComparison.Ordinal)) return p;

        var squashed = Squash(key);
        foreach (var p in installed)
            if (string.Equals(Squash(Normalize(p)), squashed, StringComparison.Ordinal)) return p;

        return null;
    }

    private static string Normalize(string name) => name.Trim().Replace('_', ' ').ToLowerInvariant();

    private static string Squash(string name) => string.Concat(name.Where(c => !char.IsWhiteSpace(c)));
}
