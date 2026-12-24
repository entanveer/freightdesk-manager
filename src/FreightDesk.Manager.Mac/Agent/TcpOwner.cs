using System.Globalization;
using FreightDesk.Manager.Mac;

namespace FreightDesk.Manager.Service;

/// <summary>Mac version of the lookup <see cref="WebSocketServer"/> logs when another program holds the port.</summary>
internal static class TcpOwner
{
    public static (int Pid, string? ProcessName)? FindListener(int port)
    {
        try
        {
            return Parse(new SystemCommand().Run("/usr/sbin/lsof", ["-nP", $"-iTCP:{port}", "-sTCP:LISTEN", "-Fpc"]));
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary><c>-F</c> output: one field per line, <c>p</c> process id, <c>c</c> command name.</summary>
    internal static (int Pid, string? ProcessName)? Parse(string text)
    {
        var lines = text.Split('\n');
        var pid = lines.FirstOrDefault(l => l.StartsWith('p'));
        return pid is not null && int.TryParse(pid.AsSpan(1), CultureInfo.InvariantCulture, out var id)
            ? (id, lines.FirstOrDefault(l => l.StartsWith('c'))?[1..]) : null;
    }
}
