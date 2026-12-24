using FreightDesk.Manager.Core.Printing;
using FreightDesk.Manager.Printing;

namespace FreightDesk.Manager.Mac.Printing;

/// <summary>
/// Printers from CUPS, the Mac's print system. FDO is given the queue name with spaces for underscores, the form it
/// has saved since the first Mac app; <see cref="PrinterNameResolver"/> maps it back.
/// </summary>
internal sealed class CupsCatalog(ICommand command, TimeProvider time, ILogger<CupsCatalog> logger) : IPrinterCatalog, IPrinterResolver
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(10);
    private readonly Lock _gate = new();
    private IReadOnlyList<string> _queues = [];
    private DateTimeOffset _readAt = DateTimeOffset.MinValue;

    public IReadOnlyList<string> GetPrinterNames() => Queues().Select(DisplayName).Distinct().ToList();

    public IReadOnlyList<string>? GetPaperNames(string printer)
    {
        if (Resolve(printer) is not { } info) return null;
        try
        {
            return CupsOptions.PaperChoices(command.Run("/usr/bin/lpoptions", ["-p", info.Port, "-l"]));
        }
        catch (IOException ex)
        {
            logger.LogInformation("Paper sizes of {Printer} are not available: {Message}", info.Name, ex.Message);
            return [];
        }
    }

    /// <summary>The returned <see cref="PrinterInfo.Port"/> is the CUPS queue.</summary>
    public PrinterInfo? Resolve(string requested) => Find(requested, Queues()) ?? Find(requested, Queues(refresh: true));

    private static PrinterInfo? Find(string requested, IReadOnlyList<string> queues) =>
        PrinterNameResolver.Resolve(requested, queues) is { } queue ? new PrinterInfo(DisplayName(queue), queue, "", 0, 0) : null;

    private static string DisplayName(string queue) => queue.Replace('_', ' ');

    private IReadOnlyList<string> Queues(bool refresh = false)
    {
        lock (_gate)
        {
            if (!refresh && time.GetUtcNow() - _readAt < CacheFor) return _queues;
            try
            {
                _queues = CupsOptions.ParseQueues(command.Run("/usr/bin/lpstat", ["-a"]));
            }
            catch (IOException ex)
            {
                // lpstat also fails when no printer is installed.
                if (_queues.Count > 0 || _readAt == DateTimeOffset.MinValue) logger.LogInformation("No printers: {Message}", ex.Message);
                _queues = [];
            }
            _readAt = time.GetUtcNow();
            return _queues;
        }
    }
}

/// <summary>Sends PDFs to CUPS with <c>lp</c>. Like on Windows, a job counts as printed once the print system has accepted it.</summary>
internal sealed class CupsPdfPrinter(ICommand command, ILogger<CupsPdfPrinter> logger) : IPdfPrinter
{
    public void Print(PrinterInfo printer, IReadOnlyList<string> pdfFiles, PdfPrintSettings settings, CancellationToken ct)
    {
        string? media = null;
        if (settings.ApplyPaper)
        {
            try
            {
                media = CupsOptions.ChooseMedia(settings.Paper, CupsOptions.PaperChoices(command.Run("/usr/bin/lpoptions", ["-p", printer.Port, "-l"], ct)));
            }
            catch (IOException ex)
            {
                logger.LogInformation("Paper sizes of {Printer} are not available, using its default: {Message}", printer.Name, ex.Message);
            }
        }
        foreach (var file in pdfFiles)
        {
            var reply = command.Run("/usr/bin/lp", CupsOptions.LpArguments(printer.Port, file, settings, media), ct);
            logger.LogDebug("{Printer}, paper {Media}, {Mode}: {Reply}", printer.Name, media ?? "default", settings.Mode, reply.Trim());
        }
    }
}

internal static class CupsOptions
{
    private static readonly string[] Label4x6 = ["4x6", "4x6in", "w288h432", "4x6.Fullbleed", "na_index-4x6_4x6in"];
    private static readonly string[] Letter = ["Letter", "na_letter_8.5x11in", "8.5x11", "8.5x11in"];

    /// <summary>
    /// <c>lpstat -a</c> starts each line with the queue name in every macOS language; continuation lines are indented.
    /// </summary>
    public static IReadOnlyList<string> ParseQueues(string text) =>
        text.Split('\n').Where(l => l.Length > 0 && !char.IsWhiteSpace(l[0])).Select(l => l.Split((char[]?)null, 2)[0]).Distinct().ToList();

    /// <summary>The choices on the <c>PageSize/…: A *B C</c> line of <c>lpoptions -l</c>.</summary>
    public static IReadOnlyList<string> PaperChoices(string options)
    {
        var line = options.Split('\n').FirstOrDefault(l => l.StartsWith("PageSize/", StringComparison.OrdinalIgnoreCase) || l.StartsWith("media/", StringComparison.OrdinalIgnoreCase));
        if (line is null) return [];
        return line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(c => c.TrimStart('*')).ToList();
    }

    /// <summary>
    /// The queue's own name for the paper FDO sent, or null for the printer's default. A4 means "default" here: FDO sends
    /// it for every document, and a US printer told to use A4 stops and asks for paper.
    /// </summary>
    public static string? ChooseMedia(string paper, IReadOnlyList<string> choices)
    {
        var is4x6 = paper.Trim().Equals("4x6", StringComparison.OrdinalIgnoreCase);
        if (!is4x6 && !PaperMap.IsLetter(paper)) return null;
        foreach (var name in is4x6 ? Label4x6 : Letter)
            if (choices.FirstOrDefault(c => c.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } hit) return hit;
        return is4x6 && choices.Any(c => c.StartsWith("Custom", StringComparison.OrdinalIgnoreCase)) ? "Custom.4x6in" : null;
    }

    public static IReadOnlyList<string> LpArguments(string queue, string file, PdfPrintSettings settings, string? media)
    {
        var args = new List<string> { "-d", queue, "-t", settings.DocumentName };
        if (media is not null) args.AddRange(["-o", "media=" + media]);
        args.AddRange(["-o", settings.Mode switch
        {
            LayoutMode.Actual => "print-scaling=none",
            LayoutMode.Fill => "print-scaling=fill",
            _ => "fit-to-page",
        }]);
        var orientation = settings.Rotation switch { RotationSetting.R90 => "4", RotationSetting.R270 => "5", RotationSetting.R180 => "6", _ => null };
        if (orientation is not null) args.AddRange(["-o", "orientation-requested=" + orientation]);
        args.Add(file);
        return args;
    }
}
