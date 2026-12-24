using System.Text;
using System.Text.Json;

namespace FreightDesk.Manager.Core.Ipc;

/// <summary>
/// Service -> tray hand-off of print jobs that need the user's desktop (Microsoft Print to PDF, XPS,
/// OneNote, PORTPROMPT: ports), plan A3.6.7. The tray in each interactive session listens on
/// <c>\\.\pipe\FreightDesk.Manager.UserPrint.&lt;sessionId&gt;</c>; only LocalSystem may connect.
/// Wire format: int32 length + UTF-8 JSON header, then per file int64 length + bytes; reply int32 length + JSON.
/// </summary>
public static class UserPrintPipe
{
    public const string Prefix = "FreightDesk.Manager.UserPrint.";
    public const int MaxHeaderBytes = 64 * 1024;
    public const long MaxFileBytes = 64L * 1024 * 1024;

    public static string NameFor(int sessionId) => Prefix + sessionId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static async Task WriteJsonAsync<T>(Stream s, T value, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        await s.WriteAsync(BitConverter.GetBytes(bytes.Length), ct).ConfigureAwait(false);
        await s.WriteAsync(bytes, ct).ConfigureAwait(false);
    }

    public static async Task<T> ReadJsonAsync<T>(Stream s, CancellationToken ct)
    {
        var len = BitConverter.ToInt32(await ReadExactAsync(s, 4, ct).ConfigureAwait(false));
        if (len <= 0 || len > MaxHeaderBytes) throw new InvalidDataException($"bad header length {len}");
        var bytes = await ReadExactAsync(s, len, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes) ?? throw new InvalidDataException("empty header");
    }

    public static async Task WriteFileAsync(Stream s, string path, CancellationToken ct)
    {
        await using var f = File.OpenRead(path);
        await s.WriteAsync(BitConverter.GetBytes(f.Length), ct).ConfigureAwait(false);
        await f.CopyToAsync(s, ct).ConfigureAwait(false);
    }

    public static async Task ReadFileAsync(Stream s, string destination, CancellationToken ct)
    {
        var len = BitConverter.ToInt64(await ReadExactAsync(s, 8, ct).ConfigureAwait(false));
        if (len < 0 || len > MaxFileBytes) throw new InvalidDataException($"bad file length {len}");
        await using var f = File.Create(destination);
        var buf = new byte[81920];
        while (len > 0)
        {
            var n = await s.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, len)), ct).ConfigureAwait(false);
            if (n == 0) throw new EndOfStreamException();
            await f.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
            len -= n;
        }
    }

    private static async Task<byte[]> ReadExactAsync(Stream s, int count, CancellationToken ct)
    {
        var buf = new byte[count];
        await s.ReadExactlyAsync(buf, ct).ConfigureAwait(false);
        return buf;
    }
}

/// <summary>Job header sent by the service. Settings mirror PdfPrintSettings (enums as their names).</summary>
public sealed record UserPrintRequest(string JobId, string Printer, int FileCount, string Paper, string Mode, string Rotation,
    bool ApplyPaper, int DpiCap, string DocumentName);

/// <summary>Tray reply.</summary>
public sealed record UserPrintReply(bool Ok, string? Message);
