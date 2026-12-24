using FreightDesk.Manager.Core.V0;

namespace FreightDesk.Manager.Core.Printing;

/// <summary>Printers visible to the agent (plan §3.6.8).</summary>
public interface IPrinterCatalog
{
    IReadOnlyList<string> GetPrinterNames();

    /// <summary>Paper names for <c>stock</c>, or null when the printer is unknown.</summary>
    IReadOnlyList<string>? GetPaperNames(string printer);
}

/// <summary>Who asked for a job: used for logging and the per-user fallback (§3.6.7).</summary>
public sealed record RequestContext(string ConnectionId, string? Origin, int? ClientProcessId = null);

public enum PrintOutcomeCode
{
    Printed,
    BadRequest,
    PrinterNotFound,
    PrinterRequiresUserSession,
    UrlNotAllowed,
    DownloadFailed,
    UnsupportedFormat,
    PrintFailed,
    QueueFull,
}

public sealed record PrintOutcome(PrintOutcomeCode Code, string? Message = null)
{
    public bool Success => Code == PrintOutcomeCode.Printed;
    public static readonly PrintOutcome Printed = new(PrintOutcomeCode.Printed);
}

/// <summary>Accepts v0 print requests; completes when the job has printed or failed (legacy agents reply after completion).</summary>
public interface IPrintService
{
    Task<PrintOutcome> PrintAsync(V0PrintRequest request, RequestContext context, CancellationToken ct);
}
