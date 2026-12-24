using System.Diagnostics;

namespace FreightDesk.Manager.Mac;

/// <summary>Runs the macOS command-line tools the app relies on (lp, lpstat, ioreg, launchctl).</summary>
internal interface ICommand
{
    /// <summary>Returns standard output. Throws <see cref="IOException"/> when the tool fails or is missing.</summary>
    string Run(string file, IReadOnlyList<string> args, CancellationToken ct = default);
}

internal sealed class SystemCommand(TimeSpan? limit = null) : ICommand
{
    private readonly TimeSpan _limit = limit ?? TimeSpan.FromSeconds(30);

    public string Run(string file, IReadOnlyList<string> args, CancellationToken ct = default)
    {
        var start = new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        try
        {
            using var p = Process.Start(start) ?? throw new IOException($"{file} did not start");
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stop.CancelAfter(_limit);
            using var kill = stop.Token.Register(() => { try { p.Kill(); } catch (InvalidOperationException) { } });
            var error = p.StandardError.ReadToEndAsync(CancellationToken.None);
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            ct.ThrowIfCancellationRequested();
            if (stop.IsCancellationRequested) throw new IOException($"{Path.GetFileName(file)} took longer than {_limit.TotalSeconds:0} seconds");
            if (p.ExitCode != 0) throw new IOException($"{Path.GetFileName(file)} failed: {error.GetAwaiter().GetResult().Trim()}");
            return output;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new IOException($"{file}: {ex.Message}", ex);
        }
    }
}
