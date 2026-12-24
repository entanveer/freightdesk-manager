using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FreightDesk.Manager.Printing;

public sealed class DownloadRejectedException(string message) : Exception(message);

/// <summary>
/// Downloads label files for printing (plan §3.6.2, §9.2): https only, host allowlist, no IP literals,
/// user info or non-default ports, redirects followed manually (max 3) and re-checked, size cap,
/// %PDF- magic check, 2 retries on network/5xx errors.
/// </summary>
public sealed class LabelDownloader(HttpClient http, IOptionsMonitor<DownloadOptions> options, ILogger<LabelDownloader> logger)
{
    public const string HttpClientName = "labels";
    private const int MaxRedirects = 3;
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];

    /// <summary>Validates a URL against the policy without fetching it.</summary>
    public Uri Validate(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw new DownloadRejectedException("not an absolute URL");
        if (uri.Scheme != Uri.UriSchemeHttps)
            throw new DownloadRejectedException($"scheme '{uri.Scheme}' is not allowed (https only)");
        if (uri.HostNameType != UriHostNameType.Dns)
            throw new DownloadRejectedException("IP-literal hosts are not allowed");
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new DownloadRejectedException("user info in URLs is not allowed");
        if (!uri.IsDefaultPort)
            throw new DownloadRejectedException("non-default ports are not allowed");
        if (!FreightDesk.Manager.Core.WildcardList.Matches(options.CurrentValue.AllowedHosts, uri.IdnHost))
            throw new DownloadRejectedException($"host '{uri.IdnHost}' is not in download.allowedHosts");
        return uri;
    }

    public async Task DownloadAsync(string url, string destination, CancellationToken ct)
    {
        var uri = Validate(url);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await DownloadOnceAsync(uri, destination, ct).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (attempt < RetryDelays.Length && IsTransient(ex) && !ct.IsCancellationRequested)
            {
                logger.LogInformation("Download of {Url} failed ({Message}); retrying", Redact(uri), ex.Message);
                await Task.Delay(RetryDelays[attempt], ct).ConfigureAwait(false);
            }
        }
    }

    private async Task DownloadOnceAsync(Uri uri, string destination, CancellationToken ct)
    {
        var o = options.CurrentValue;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, o.TimeoutSeconds)));

        var current = uri;
        for (var hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);

            if (IsRedirect(response.StatusCode))
            {
                if (hop >= MaxRedirects) throw new DownloadRejectedException("too many redirects");
                var location = response.Headers.Location ?? throw new HttpRequestException("redirect without Location");
                current = Validate(new Uri(current, location).AbsoluteUri);
                continue;
            }

            if (response.StatusCode != HttpStatusCode.OK)
                throw new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);

            if (response.Content.Headers.ContentLength is { } len && len > o.MaxBytes)
                throw new DownloadRejectedException($"file is larger than {o.MaxBytes} bytes");

            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using (var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long total = 0;
                int n;
                while ((n = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    total += n;
                    if (total > o.MaxBytes) throw new DownloadRejectedException($"file is larger than {o.MaxBytes} bytes");
                    await target.WriteAsync(buffer.AsMemory(0, n), timeout.Token).ConfigureAwait(false);
                }
            }

            if (!LooksLikePdf(destination))
                throw new DownloadRejectedException("the file is not a PDF");
            return;
        }
    }

    /// <summary>PDF header within the first 1024 bytes (the spec allows leading bytes).</summary>
    internal static bool LooksLikePdf(string path)
    {
        Span<byte> head = stackalloc byte[1024];
        using var f = File.OpenRead(path);
        var n = f.Read(head);
        return head[..n].IndexOf("%PDF-"u8) >= 0;
    }

    private static bool IsRedirect(HttpStatusCode s) =>
        s is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static bool IsTransient(Exception ex) => ex switch
    {
        HttpRequestException h => h.StatusCode is null || (int)h.StatusCode >= 500,
        IOException => true,
        TaskCanceledException => true, // per-attempt timeout
        _ => false,
    };

    /// <summary>Label file names carry tracking numbers (PII-adjacent): log host and a truncated path only (§3.3).</summary>
    public static string Redact(Uri uri)
    {
        var path = uri.AbsolutePath;
        var slash = path.LastIndexOf('/');
        var file = slash >= 0 ? path[(slash + 1)..] : path;
        var shortName = file.Length > 6 ? file[..3] + "…" + file[^4..] : file;
        return $"{uri.Scheme}://{uri.Host}{(slash > 0 ? path[..slash] : "")}/{shortName}";
    }
}
