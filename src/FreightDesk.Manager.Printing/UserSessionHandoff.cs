using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FreightDesk.Manager.Core.Ipc;
using Microsoft.Extensions.Logging;

namespace FreightDesk.Manager.Printing;

/// <summary>Result of handing a job to the user's session.</summary>
public sealed record UserSessionResult(bool PrintedInSession, string? SavedFolder, string? Error = null);

/// <summary>Prints jobs that need a user desktop (Save dialog printers), plan A3.6.7.</summary>
public interface IUserSessionPrintHandoff
{
    Task<UserSessionResult> PrintAsync(string jobId, PrinterInfo printer, IReadOnlyList<string> files, PdfPrintSettings settings, CancellationToken ct);
}

/// <summary>
/// Sends the job over <see cref="UserPrintPipe"/> to the tray in the active console session (then any other
/// session with a tray), which prints it so the Save dialog appears on the user's desktop. With no tray
/// running, the PDFs are saved to <c>%PUBLIC%\Documents\FreightDesk</c> instead.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class TrayPipeHandoff(ILogger<TrayPipeHandoff> logger) : IUserSessionPrintHandoff
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan UserTimeout = TimeSpan.FromMinutes(10); // the user may sit on the Save dialog

    public string FallbackFolder { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "FreightDesk");

    public async Task<UserSessionResult> PrintAsync(string jobId, PrinterInfo printer, IReadOnlyList<string> files, PdfPrintSettings settings, CancellationToken ct)
    {
        foreach (var session in CandidateSessions())
        {
            try
            {
                var r = await TrySessionAsync(session, jobId, printer, files, settings, ct).ConfigureAwait(false);
                if (r is not null) return r;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or InvalidDataException)
            {
                logger.LogInformation("Job {JobId}: tray in session {Session} not usable ({Message})", jobId, session, ex.Message);
            }
        }
        return SaveToFolder(jobId, printer, files, settings);
    }

    private async Task<UserSessionResult?> TrySessionAsync(int session, string jobId, PrinterInfo printer, IReadOnlyList<string> files,
        PdfPrintSettings settings, CancellationToken ct)
    {
        await using var pipe = new NamedPipeClientStream(".", UserPrintPipe.NameFor(session), PipeDirection.InOut, PipeOptions.Asynchronous);
        using (var connect = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connect.CancelAfter(ConnectTimeout);
            try { await pipe.ConnectAsync(connect.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        }
        if (!IsOurTray(pipe, out var server))
        {
            logger.LogWarning("Pipe for session {Session} is served by '{Server}', not the FreightDesk tray; ignored", session, server);
            return null;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(UserTimeout);
        var header = new UserPrintRequest(jobId, printer.Name, files.Count, settings.Paper, settings.Mode.ToString(), settings.Rotation.ToString(),
            settings.ApplyPaper, settings.DpiCap, settings.DocumentName);
        await UserPrintPipe.WriteJsonAsync(pipe, header, cts.Token).ConfigureAwait(false);
        foreach (var f in files) await UserPrintPipe.WriteFileAsync(pipe, f, cts.Token).ConfigureAwait(false);
        await pipe.FlushAsync(cts.Token).ConfigureAwait(false);
        var reply = await UserPrintPipe.ReadJsonAsync<UserPrintReply>(pipe, cts.Token).ConfigureAwait(false);
        logger.LogInformation("Job {JobId}: printed to {Printer} by the tray in session {Session}: {Result}", jobId, printer.Name, session,
            reply.Ok ? "ok" : reply.Message);
        return new UserSessionResult(reply.Ok, null, reply.Ok ? null : reply.Message);
    }

    private UserSessionResult SaveToFolder(string jobId, PrinterInfo printer, IReadOnlyList<string> files, PdfPrintSettings settings)
    {
        Directory.CreateDirectory(FallbackFolder);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var baseName = string.Concat(settings.DocumentName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Replace(' ', '-');
        for (var i = 0; i < files.Count; i++)
        {
            var suffix = files.Count == 1 ? "" : $"-{i + 1}";
            File.Copy(files[i], Path.Combine(FallbackFolder, $"{baseName}-{stamp}{suffix}.pdf"), overwrite: true);
        }
        logger.LogInformation("Job {JobId}: no FreightDesk tray is running to show the {Printer} Save dialog; saved {Count} PDF(s) to {Folder}",
            jobId, printer.Name, files.Count, FallbackFolder);
        return new UserSessionResult(false, FallbackFolder);
    }

    /// <summary>Active console session first, then any other session that has a tray pipe.</summary>
    private static IEnumerable<int> CandidateSessions()
    {
        var sessions = new List<int>();
        var console = unchecked((int)WTSGetActiveConsoleSessionId());
        if (console > 0) sessions.Add(console);
        try
        {
            foreach (var p in Directory.GetFiles(@"\\.\pipe\"))
            {
                var name = Path.GetFileName(p);
                if (name.StartsWith(UserPrintPipe.Prefix, StringComparison.Ordinal) &&
                    int.TryParse(name.AsSpan(UserPrintPipe.Prefix.Length), out var id) && id > 0 && !sessions.Contains(id))
                    sessions.Add(id);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return sessions;
    }

    private static bool IsOurTray(NamedPipeClientStream pipe, out string server)
    {
        server = "unknown";
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var pid)) return false;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            var path = p.MainModule?.FileName ?? "";
            server = path;
            var expected = Path.Combine(AppContext.BaseDirectory, "FreightDesk.Manager.Tray.exe");
            return string.Equals(Path.GetFullPath(path), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverProcessId);
}
