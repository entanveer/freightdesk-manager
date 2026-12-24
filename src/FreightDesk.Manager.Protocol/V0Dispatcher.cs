using FreightDesk.Manager.Core.Printing;
using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Core.V0;
using Microsoft.Extensions.Logging;

namespace FreightDesk.Manager.Protocol;

/// <summary>Per-connection state the dispatcher needs.</summary>
public interface IV0Connection
{
    RequestContext Context { get; }

    /// <summary>Set once the connection sent <c>scales</c>; only such connections get unsolicited <c>scales</c> pushes (§3.4).</summary>
    bool WantsScalePush { get; set; }
}

/// <summary>
/// Handles frozen v0 commands (plan §4.2) and the PR 2335 scale commands (§4.5). Every frame gets
/// exactly one reply; nothing here closes a connection.
/// </summary>
public sealed class V0Dispatcher(IPrinterCatalog printers, IPrintService printing, IScaleService scales, ILogger<V0Dispatcher> logger)
{
    public async Task<string> HandleAsync(V0Frame frame, IV0Connection connection, CancellationToken ct)
    {
        try
        {
            switch (frame.Command)
            {
                case "loadprinters":
                    return V0Replies.LoadPrinters(printers.GetPrinterNames());

                case "print":
                    if (!V0PrintRequest.TryParse(frame, out var request))
                    {
                        logger.LogWarning("Malformed print frame from {ConnId} ({Fields} fields)", connection.Context.ConnectionId, frame.Args.Count + 1);
                        return V0Replies.Print(false);
                    }
                    var outcome = await printing.PrintAsync(request!, connection.Context, ct).ConfigureAwait(false);
                    return V0Replies.Print(outcome.Success);

                case "stock":
                    return V0Replies.Stock(printers.GetPaperNames(frame.Arg(0).Trim()));

                case "scales":
                    connection.WantsScalePush = true;
                    return V0Replies.Scales(scales.ListScales());

                case "read_weight":
                    var rw = V0ReadWeightRequest.TryParse(frame, out var error);
                    if (rw is null)
                    {
                        logger.LogDebug("Bad read_weight frame: {Error}", error);
                        return V0Replies.ReadWeightError(ScaleErrorCodes.BadRequest);
                    }
                    var result = scales.ReadWeight(rw.Port, rw.Line);
                    return result.Reading is { } reading
                        ? V0Replies.ReadWeight(reading, rw.Port.Trim())
                        : V0Replies.ReadWeightError(result.Error ?? ScaleErrorCodes.Internal);

                default:
                    // Initialize, FirstInitialize, empty and unknown frames (§1.5.1 rule 3).
                    return V0Replies.NoData(frame.Command);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "v0 {Command} failed", frame.Command);
            return frame.Command == "read_weight" ? V0Replies.ReadWeightError(ScaleErrorCodes.Internal) : V0Replies.Internal();
        }
    }
}
