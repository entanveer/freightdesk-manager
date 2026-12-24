using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using FreightDesk.Manager.Core.Ipc;
using FreightDesk.Manager.Printing;
using Microsoft.Extensions.Logging.Abstractions;

namespace FreightDesk.Manager.Tray;

/// <summary>
/// Prints jobs the service hands over for Save-dialog printers (Microsoft Print to PDF, XPS, OneNote,
/// PORTPROMPT:), so the dialog shows on this user's desktop (plan A3.6.7). Listens on
/// <see cref="UserPrintPipe"/> for this session; the pipe ACL lets only LocalSystem (the service) connect.
/// </summary>
internal sealed class TrayPrintServer : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly string _name = UserPrintPipe.NameFor(Process.GetCurrentProcess().SessionId);
    private readonly WinSpoolPrinterCatalog _catalog = new(TimeProvider.System, NullLogger<WinSpoolPrinterCatalog>.Instance);
    private readonly GdiPdfPrinter _printer;
    private Task? _loop;

    public TrayPrintServer() => _printer = new GdiPdfPrinter(_catalog, NullLogger<GdiPdfPrinter>.Instance);

    public void Start() => _loop = Task.Run(() => LoopAsync(_cts.Token));

    private async Task LoopAsync(CancellationToken ct)
    {
        TrayLog.Info($"Print hand-off pipe listening ({_name})");
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(_name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 0, 0, BuildSecurity());
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                await HandleAsync(pipe, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                TrayLog.Warn($"Print hand-off failed: {ex.Message}");
                try { await Task.Delay(1000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
            finally
            {
                if (pipe is not null) await pipe.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        var req = await UserPrintPipe.ReadJsonAsync<UserPrintRequest>(pipe, ct).ConfigureAwait(false);
        if (req.FileCount is < 1 or > 50) throw new InvalidDataException($"bad file count {req.FileCount}");
        var dir = Path.Combine(Path.GetTempPath(), "FreightDesk", "print", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        UserPrintReply reply;
        try
        {
            var files = new List<string>();
            for (var i = 0; i < req.FileCount; i++)
            {
                var f = Path.Combine(dir, $"{i}.pdf");
                await UserPrintPipe.ReadFileAsync(pipe, f, ct).ConfigureAwait(false);
                files.Add(f);
            }
            TrayLog.Info($"Job {req.JobId}: printing {files.Count} document(s) to '{req.Printer}' in this session");
            reply = await Task.Run(() => Print(req, files, ct), ct).ConfigureAwait(false);
            TrayLog.Info($"Job {req.JobId}: {(reply.Ok ? "done" : "failed: " + reply.Message)}");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        await UserPrintPipe.WriteJsonAsync(pipe, reply, ct).ConfigureAwait(false);
        await pipe.FlushAsync(ct).ConfigureAwait(false);
    }

    private UserPrintReply Print(UserPrintRequest req, List<string> files, CancellationToken ct)
    {
        var info = _catalog.Resolve(req.Printer);
        if (info is null) return new UserPrintReply(false, $"printer '{req.Printer}' not found in the user session");
        var settings = new PdfPrintSettings(req.Paper,
            Enum.TryParse<LayoutMode>(req.Mode, out var m) ? m : LayoutMode.Fit,
            Enum.TryParse<RotationSetting>(req.Rotation, out var r) ? r : RotationSetting.Auto,
            req.ApplyPaper, req.DpiCap, req.DocumentName);
        try
        {
            _printer.Print(info, files, settings, ct);
            return new UserPrintReply(true, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Cancelling the Save dialog ends up here too (StartDoc fails with ERROR_CANCELLED).
            return new UserPrintReply(false, ex.Message);
        }
    }

    /// <summary>Only LocalSystem may open the pipe; this user may create further instances.</summary>
    private static PipeSecurity BuildSecurity()
    {
        var s = new PipeSecurity();
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        using var me = WindowsIdentity.GetCurrent();
        s.AddAccessRule(new PipeAccessRule(me.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return s;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        _cts.Dispose();
    }
}
