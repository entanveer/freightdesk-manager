namespace FreightDesk.Manager.Tray;

/// <summary>"--update-selftest": the update check + download + verification path, without installing.</summary>
internal static class UpdateSelfTest
{
    public static int Run(string reportPath, string current)
    {
        var lines = new List<string>();
        using var updates = new UpdateChecker();
        lines.Add("base: " + updates.BaseUrl);
        lines.Add("check: " + updates.CheckUrl(current));
        var r = updates.CheckAsync(current, CancellationToken.None).GetAwaiter().GetResult();
        lines.Add($"outcome: {r.Outcome}, current {r.Current}, latest {r.Latest}, url {r.DownloadUrl}, sha256 {r.Sha256}, size {r.Size}, error {r.Error}");
        var code = 0;
        if (r.Outcome == UpdateOutcome.UpdateAvailable && r.CanInstall)
        {
            try
            {
                var path = updates.DownloadAsync(r, null, CancellationToken.None).GetAwaiter().GetResult();
                lines.Add($"downloaded and verified: {path} ({new FileInfo(path).Length} bytes)");
                lines.Add($"would run: msiexec.exe /i \"{path}\" /passive /norestart (elevated)");
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or InvalidOperationException)
            {
                lines.Add("download failed: " + ex.Message);
                code = 2;
            }
        }
        File.WriteAllLines(reportPath, lines);
        return code;
    }
}
