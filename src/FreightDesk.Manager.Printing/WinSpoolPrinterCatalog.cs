using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FreightDesk.Manager.Core.Printing;
using FreightDesk.Manager.Printing.Native;
using Microsoft.Extensions.Logging;

namespace FreightDesk.Manager.Printing;

public sealed record PrinterInfo(string Name, string Port, string Driver, uint Attributes, uint Status)
{
    /// <summary>
    /// Printers that open a Save dialog or need a user desktop: never printed from Session 0 (plan §3.6.7).
    /// The tray delegation path (M3) handles them; until then they fail with PRINTER_REQUIRES_USER_SESSION.
    /// </summary>
    public bool RequiresUserSession =>
        Port.Equals("PORTPROMPT:", StringComparison.OrdinalIgnoreCase) ||
        Port.StartsWith("SHRFAX:", StringComparison.OrdinalIgnoreCase) ||
        Driver.Contains("Microsoft Print To PDF", StringComparison.OrdinalIgnoreCase) ||
        Driver.Contains("XPS Document Writer", StringComparison.OrdinalIgnoreCase) ||
        Driver.Contains("OneNote", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Printer discovery with <c>EnumPrinters(LOCAL|CONNECTIONS, 2)</c>, cached for 30 s (plan §3.6.8).
/// Under LocalSystem this lists local printers and machine-wide connections only (§3.6.7).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WinSpoolPrinterCatalog(TimeProvider time, ILogger<WinSpoolPrinterCatalog> logger) : IPrinterCatalog
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);
    private readonly object _gate = new();
    private IReadOnlyList<PrinterInfo> _cache = [];
    private DateTimeOffset _cachedAt = DateTimeOffset.MinValue;

    public IReadOnlyList<string> GetPrinterNames() => GetPrinters().Select(p => p.Name).ToList();

    public IReadOnlyList<PrinterInfo> GetPrinters(bool refresh = false)
    {
        lock (_gate)
        {
            if (!refresh && time.GetUtcNow() - _cachedAt < CacheFor) return _cache;
            try
            {
                _cache = Enumerate();
                _cachedAt = time.GetUtcNow();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Printer enumeration failed");
            }
            return _cache;
        }
    }

    public PrinterInfo? Resolve(string requested)
    {
        var printers = GetPrinters();
        var name = PrinterNameResolver.Resolve(requested, printers.Select(p => p.Name).ToList());
        if (name is null)
        {
            printers = GetPrinters(refresh: true); // a printer may have been added since the last enumeration
            name = PrinterNameResolver.Resolve(requested, printers.Select(p => p.Name).ToList());
        }
        return name is null ? null : printers.First(p => p.Name == name);
    }

    public IReadOnlyList<string>? GetPaperNames(string printer)
    {
        var info = Resolve(printer);
        if (info is null) return null;
        try
        {
            var count = Win32Printing.DeviceCapabilities(info.Name, info.Port, Win32Printing.DC_PAPERNAMES, IntPtr.Zero, IntPtr.Zero);
            if (count <= 0) return [];
            const int nameChars = 64;
            var buffer = Marshal.AllocHGlobal(count * nameChars * 2);
            try
            {
                count = Win32Printing.DeviceCapabilities(info.Name, info.Port, Win32Printing.DC_PAPERNAMES, buffer, IntPtr.Zero);
                var names = new List<string>(Math.Max(0, count));
                for (var i = 0; i < count; i++)
                {
                    var s = Marshal.PtrToStringUni(buffer + i * nameChars * 2, nameChars).TrimEnd('\0');
                    var nul = s.IndexOf('\0', StringComparison.Ordinal);
                    names.Add((nul >= 0 ? s[..nul] : s).Trim());
                }
                return names.Where(n => n.Length > 0).Distinct().ToList();
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception ex)
        {
            logger.LogInformation(ex, "DC_PAPERNAMES failed for {Printer}", info.Name);
            return [];
        }
    }

    /// <summary>Paper codes the driver supports (DC_PAPERS).</summary>
    public IReadOnlyList<short> GetPaperCodes(PrinterInfo info)
    {
        var count = Win32Printing.DeviceCapabilities(info.Name, info.Port, Win32Printing.DC_PAPERS, IntPtr.Zero, IntPtr.Zero);
        if (count <= 0) return [];
        var buffer = Marshal.AllocHGlobal(count * 2);
        try
        {
            count = Win32Printing.DeviceCapabilities(info.Name, info.Port, Win32Printing.DC_PAPERS, buffer, IntPtr.Zero);
            var codes = new short[Math.Max(0, count)];
            Marshal.Copy(buffer, codes, 0, codes.Length);
            return codes;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static List<PrinterInfo> Enumerate()
    {
        const uint flags = Win32Printing.PRINTER_ENUM_LOCAL | Win32Printing.PRINTER_ENUM_CONNECTIONS;
        Win32Printing.EnumPrinters(flags, null, 2, IntPtr.Zero, 0, out var needed, out _);
        if (needed == 0) return [];

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!Win32Printing.EnumPrinters(flags, null, 2, buffer, needed, out _, out var returned))
                throw Win32Printing.LastError("EnumPrinters");

            var size = Marshal.SizeOf<Win32Printing.PRINTER_INFO_2>();
            var list = new List<PrinterInfo>((int)returned);
            for (var i = 0; i < returned; i++)
            {
                var pi = Marshal.PtrToStructure<Win32Printing.PRINTER_INFO_2>(buffer + i * size);
                var name = Marshal.PtrToStringUni(pi.pPrinterName);
                if (string.IsNullOrEmpty(name)) continue;
                list.Add(new PrinterInfo(name, Marshal.PtrToStringUni(pi.pPortName) ?? "", Marshal.PtrToStringUni(pi.pDriverName) ?? "",
                    pi.Attributes, pi.Status));
            }
            return list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
