using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using FreightDesk.Manager.Core;

namespace FreightDesk.Manager.Tray;

internal enum UpdateOutcome { UpToDate, UpdateAvailable, NoRelease, Failed }

internal sealed record UpdateCheckResult(UpdateOutcome Outcome, string Current, string? Latest = null, Uri? DownloadUrl = null,
    bool Mandatory = false, string? Error = null, string? Sha256 = null, long Size = 0, string? Notes = null)
{
    /// <summary>The server described the file well enough (sha256 + size) to download and install it automatically.</summary>
    public bool CanInstall => Sha256 is { Length: 64 } && Size > 0 && DownloadUrl is not null;
}

/// <summary>
/// Update check against FDO's <c>check_printing_service</c> (on start, every 6 h, and "Check for updates").
/// The base URL defaults to https://freightdesk.online and can be pointed at a dev site for testing:
/// environment variable <c>FDM_UPDATE_BASEURL</c>, or the string value <c>UpdateBaseUrl</c> under
/// HKLM\SOFTWARE\FreightDesk\Manager (then HKCU). Only https FreightDesk hosts (freightdesk.online,
/// *.freightdesk.online, *.eniture-dev*.com) or a loopback address are accepted; anything else falls back to
/// the default. Releases are unsigned, so the installer is trusted through HTTPS plus the sha256 and size
/// from the check reply.
/// </summary>
internal sealed partial class UpdateChecker : IDisposable
{
    public static readonly Uri DefaultBase = new("https://freightdesk.online/");
    public static readonly Uri DefaultDownloadUrl = new("https://freightdesk.online/direct_printing_service?os=" + Os);
    private static readonly string[] AllowedHosts = ["freightdesk.online", "*.freightdesk.online", "freightdesk.eniture-dev*.com", "*.eniture-dev*.com"];

    private readonly HttpClient _http;

    public UpdateChecker(Uri? baseUrl = null)
    {
        BaseUrl = baseUrl ?? ConfiguredBase();
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = true }) { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"FreightDeskManagerTray/{AppInfo.Version}");
    }

    public Uri BaseUrl { get; }

    public Uri CheckUrl(string current) =>
        new(BaseUrl, $"check_printing_service?os={Os}&current=" + Uri.EscapeDataString(current));

    /// <summary>Base URL from FDM_UPDATE_BASEURL, then HKLM / HKCU UpdateBaseUrl, else https://freightdesk.online.</summary>
    internal static Uri ConfiguredBase()
    {
        foreach (var c in new[] { Environment.GetEnvironmentVariable("FDM_UPDATE_BASEURL") }.Concat(MachineBaseUrls()))
        {
            if (string.IsNullOrWhiteSpace(c)) continue;
            if (ParseBase(c) is { } u) return u;
            TrayLog.Warn($"Ignoring update base URL '{c}': only https FreightDesk hosts or loopback are allowed");
        }
        return DefaultBase;
    }

    internal static Uri? ParseBase(string text)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var u) || !IsAllowed(u)) return null;
        return new Uri(u.GetLeftPart(UriPartial.Authority) + "/");
    }

    /// <summary>https on a FreightDesk host and default port, or http/https on loopback (local testing).</summary>
    internal static bool IsAllowed(Uri u)
    {
        if (!string.IsNullOrEmpty(u.UserInfo)) return false;
        if (u.IsLoopback && u.Scheme is "http" or "https") return true;
        return u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && WildcardList.Matches(AllowedHosts, u.Host);
    }

    public async Task<UpdateCheckResult> CheckAsync(string current, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, CheckUrl(current));
            req.Headers.Accept.ParseAdd("application/json");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotFound) return new(UpdateOutcome.NoRelease, current);
            if (!resp.IsSuccessStatusCode)
                return new(UpdateOutcome.Failed, current, Error: $"The update server answered HTTP {(int)resp.StatusCode}.");
            return Evaluate(current, await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false), BaseUrl);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new(UpdateOutcome.Failed, current, Error: ex is TaskCanceledException ? "The update server did not answer in time." : ex.Message);
        }
    }

    internal static UpdateCheckResult Evaluate(string current, string json) => Evaluate(current, json, DefaultBase);

    /// <summary>Compares the <c>check_printing_service</c> JSON with the installed version.</summary>
    internal static UpdateCheckResult Evaluate(string current, string json, Uri baseUrl)
    {
        string? latest, url, sha, notes;
        long size;
        bool mandatory;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string? S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            latest = S("version");
            url = S("url");
            sha = S("sha256")?.Trim().ToLowerInvariant();
            notes = S("notes");
            size = r.TryGetProperty("size", out var z) && z.ValueKind == JsonValueKind.Number && z.TryGetInt64(out var n) ? n : 0;
            mandatory = r.TryGetProperty("mandatory", out var m) && m.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return new(UpdateOutcome.Failed, current, Error: "The update server returned an unreadable answer.");
        }

        if (!SemVer.TryParse(latest, out var latestVersion))
            return new(UpdateOutcome.Failed, current, Error: "The update server returned no valid version.");
        if (sha is not null && (sha.Length != 64 || !sha.All(Uri.IsHexDigit))) sha = null;
        if (!SemVer.TryParse(current, out var currentVersion) || latestVersion > currentVersion)
            return new(UpdateOutcome.UpdateAvailable, current, latestVersion.Value.ToString(), SafeDownloadUrl(url, baseUrl), mandatory,
                Sha256: sha, Size: size, Notes: notes);
        return new(UpdateOutcome.UpToDate, current, latestVersion.Value.ToString());
    }

    internal static Uri SafeDownloadUrl(string? url) => SafeDownloadUrl(url, DefaultBase);

    /// <summary>Only https FreightDesk links (or loopback when testing locally) are used; anything else falls back to the fixed route.</summary>
    internal static Uri SafeDownloadUrl(string? url, Uri baseUrl) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsAllowed(uri) && (!uri.IsLoopback || baseUrl.IsLoopback)
            ? uri
            : new Uri(baseUrl, "direct_printing_service?os=" + Os);

    // ------------------------------------------------------------------ download + install

    /// <summary>
    /// Downloads the installer to %TEMP%\FreightDeskManager\updates and checks its size and sha256.
    /// Returns the verified file path; throws <see cref="InvalidDataException"/> when the file does not match.
    /// </summary>
    public async Task<string> DownloadAsync(UpdateCheckResult update, IProgress<int>? progress, CancellationToken ct)
    {
        if (!update.CanInstall) throw new InvalidOperationException("The update server did not describe the installer (sha256 and size).");
        var folder = Path.Combine(Path.GetTempPath(), "FreightDeskManager", "updates");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, InstallerName(update.Latest!));
        var partial = target + ".part";

        using (var resp = await _http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            if (!resp.IsSuccessStatusCode)
                throw new HttpRequestException($"The download answered HTTP {(int)resp.StatusCode}.");
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var dst = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read, lastPct = -1;
                while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > update.Size) throw new InvalidDataException("The download is larger than the update server said.");
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    var pct = (int)(total * 100 / update.Size);
                    if (pct != lastPct) progress?.Report(lastPct = pct);
                }
            }
        }

        var (ok, why) = Verify(partial, update.Sha256!, update.Size);
        if (!ok)
        {
            TryDelete(partial);
            throw new InvalidDataException(why);
        }
        TryDelete(target);
        File.Move(partial, target);
        return target;
    }

    internal static (bool Ok, string Error) Verify(string path, string sha256, long size)
    {
        var info = new FileInfo(path);
        if (info.Length != size)
            return (false, string.Create(CultureInfo.InvariantCulture, $"The download has {info.Length} bytes, expected {size}."));
        using var fs = File.OpenRead(path);
        var actual = Convert.ToHexStringLower(SHA256.HashData(fs));
        return string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase)
            ? (true, "")
            : (false, "The download's SHA-256 does not match the update server (" + actual + ").");
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose() => _http.Dispose();
}
