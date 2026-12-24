namespace FreightDesk.Manager.Printing;

/// <summary>The <c>printing</c> block of settings.json (plan §3.2, §3.6).</summary>
public sealed class PrintingOptions
{
    public const string Section = "printing";

    public int DefaultRenderDpiCap { get; set; } = 600;

    /// <summary>Printing to different printers runs in parallel up to this limit; one printer is always sequential.</summary>
    public int MaxParallelPrinters { get; set; } = 4;

    public int MaxQueuePerPrinter { get; set; } = 100;

    public int JobTimeoutSeconds { get; set; } = 120;

    /// <summary>Spool folder for downloads; defaults to <c>%ProgramData%\FreightDesk\Manager\spool</c>.</summary>
    public string? SpoolDirectory { get; set; }

    public Dictionary<string, PrinterOverride> PrinterOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string EffectiveSpoolDirectory => SpoolDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FreightDesk", "Manager", "spool");
}

/// <summary>Per-printer layout override, editable in the tray (plan §3.6.4).</summary>
public sealed class PrinterOverride
{
    /// <summary><c>fit</c> | <c>actual</c> | <c>fill</c>; null = label-type default.</summary>
    public string? ParcelLayout { get; set; }
    public string? DocumentLayout { get; set; }

    /// <summary><c>auto</c> | <c>0</c> | <c>90</c> | <c>180</c> | <c>270</c>.</summary>
    public string Rotate { get; set; } = "auto";

    /// <summary>When false, the paper sent by FDO is ignored and the printer's default stock is used.</summary>
    public bool ApplyPaper { get; set; } = true;
}

/// <summary>The <c>download</c> block (plan §3.6.2, §9.2).</summary>
public sealed class DownloadOptions
{
    public const string Section = "download";

    /// <summary>Label download hosts; <c>*</c> wildcards allowed. Includes FDO sandbox and Eniture dev servers.</summary>
    public List<string> AllowedHosts { get; set; } = ["freightdesk.online", "www.freightdesk.online", "*.freightdesk.online", "freightdesk.eniture-dev*.com", "*.eniture-dev*.com"];
    public long MaxBytes { get; set; } = 25 * 1024 * 1024;
    public int TimeoutSeconds { get; set; } = 60;
}
