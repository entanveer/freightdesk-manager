using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FreightDesk.Manager.Printing.Native;
using Microsoft.Extensions.Logging;

namespace FreightDesk.Manager.Printing;

public sealed record PdfPrintSettings(
    string Paper,
    LayoutMode Mode,
    RotationSetting Rotation,
    bool ApplyPaper,
    int DpiCap,
    string DocumentName,
    string? OutputFile = null);

/// <summary>Renders PDFs and prints them on a printer.</summary>
public interface IPdfPrinter
{
    /// <summary>Prints every page of every file as one spooler document. Throws on failure.</summary>
    void Print(PrinterInfo printer, IReadOnlyList<string> pdfFiles, PdfPrintSettings settings, CancellationToken ct);
}

/// <summary>
/// PDFium → bitmap → GDI (plan §3.6.3 option A). Each page is rendered at the printer's native
/// DPI (capped) into horizontal bands, so a Letter page at 600 dpi never needs one 130 MB bitmap,
/// and each band is copied 1:1 with StretchDIBits onto a printer DC created with a DEVMODE copy
/// (the printer's saved defaults are never changed, §3.6.5).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class GdiPdfPrinter(WinSpoolPrinterCatalog catalog, ILogger<GdiPdfPrinter> logger) : IPdfPrinter
{
    private const int BandHeight = 512;

    public void Print(PrinterInfo printer, IReadOnlyList<string> pdfFiles, PdfPrintSettings settings, CancellationToken ct)
    {
        Pdfium.EnsureInitialised();
        var devMode = BuildDevMode(printer, settings);
        var hdc = IntPtr.Zero;
        var docName = Marshal.StringToHGlobalUni(settings.DocumentName);
        var output = settings.OutputFile is null ? IntPtr.Zero : Marshal.StringToHGlobalUni(settings.OutputFile);
        var started = false;
        try
        {
            hdc = Win32Printing.CreateDC("WINSPOOL", printer.Name, null, devMode);
            if (hdc == IntPtr.Zero) throw Win32Printing.LastError($"CreateDC({printer.Name})");

            var info = new Win32Printing.DOCINFOW { cbSize = Marshal.SizeOf<Win32Printing.DOCINFOW>(), lpszDocName = docName, lpszOutput = output };
            if (Win32Printing.StartDoc(hdc, ref info) <= 0) throw Win32Printing.LastError("StartDoc");
            started = true;

            var dev = ReadGeometry(hdc);
            var mode = settings.Mode;
            logger.LogDebug("Printing on {Printer}: {W}x{H} px at {Dx}x{Dy} dpi, layout {Mode}", printer.Name,
                dev.PrintableWidth, dev.PrintableHeight, dev.DpiX, dev.DpiY, mode);

            foreach (var file in pdfFiles)
                PrintFile(hdc, file, dev, mode, settings, ct);

            if (Win32Printing.EndDoc(hdc) <= 0) throw Win32Printing.LastError("EndDoc");
            started = false;
        }
        finally
        {
            if (started) Win32Printing.AbortDoc(hdc);
            if (hdc != IntPtr.Zero) Win32Printing.DeleteDC(hdc);
            if (devMode != IntPtr.Zero) Marshal.FreeHGlobal(devMode);
            Marshal.FreeHGlobal(docName);
            if (output != IntPtr.Zero) Marshal.FreeHGlobal(output);
        }
    }

    private void PrintFile(IntPtr hdc, string file, DeviceGeometry dev, LayoutMode mode, PdfPrintSettings settings, CancellationToken ct)
    {
        var bytes = File.ReadAllBytes(file);
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            IntPtr doc;
            int pages;
            lock (Pdfium.Gate)
            {
                doc = Pdfium.FPDF_LoadMemDocument(pin.AddrOfPinnedObject(), bytes.Length, IntPtr.Zero);
                if (doc == IntPtr.Zero) throw new InvalidDataException($"PDFium could not open the document (error {Pdfium.FPDF_GetLastError()}).");
                pages = Pdfium.FPDF_GetPageCount(doc);
            }
            try
            {
                for (var i = 0; i < pages; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    PrintPage(hdc, doc, i, dev, mode, settings);
                }
            }
            finally
            {
                lock (Pdfium.Gate) Pdfium.FPDF_CloseDocument(doc);
            }
        }
        finally
        {
            pin.Free();
        }
    }

    private static void PrintPage(IntPtr hdc, IntPtr doc, int index, DeviceGeometry dev, LayoutMode mode, PdfPrintSettings settings)
    {
        if (Win32Printing.StartPage(hdc) <= 0) throw Win32Printing.LastError("StartPage");

        IntPtr page;
        float wPt, hPt;
        lock (Pdfium.Gate)
        {
            page = Pdfium.FPDF_LoadPage(doc, index);
            if (page == IntPtr.Zero) throw new InvalidDataException($"PDFium could not load page {index + 1}.");
            wPt = Pdfium.FPDF_GetPageWidthF(page);
            hPt = Pdfium.FPDF_GetPageHeightF(page);
        }

        try
        {
            // Render at device resolution, capped (plan §3.6.3). If the device DPI exceeds the cap, render at
            // the cap and let StretchDIBits scale up.
            var capX = Math.Min(dev.DpiX, settings.DpiCap);
            var capY = Math.Min(dev.DpiY, settings.DpiCap);
            var place = LayoutCalculator.Compute(wPt, hPt, dev, mode, settings.Rotation);
            var renderW = Math.Max(1, (int)Math.Round(place.Width * (capX / (double)dev.DpiX)));
            var renderH = Math.Max(1, (int)Math.Round(place.Height * (capY / (double)dev.DpiY)));

            for (var top = 0; top < renderH; top += BandHeight)
            {
                var bandH = Math.Min(BandHeight, renderH - top);
                IntPtr bitmap;
                lock (Pdfium.Gate)
                {
                    bitmap = Pdfium.FPDFBitmap_Create(renderW, bandH, 0);
                    if (bitmap == IntPtr.Zero) throw new OutOfMemoryException("PDFium bitmap allocation failed.");
                    Pdfium.FPDFBitmap_FillRect(bitmap, 0, 0, renderW, bandH, Pdfium.White);
                    // The band bitmap is a viewport onto the full-size render: shift the page up by `top`.
                    Pdfium.FPDF_RenderPageBitmap(bitmap, page, 0, -top, renderW, renderH, place.PdfiumRotate,
                        Pdfium.FPDF_ANNOT | Pdfium.FPDF_PRINTING);
                }
                try
                {
                    var header = new Win32Printing.BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<Win32Printing.BITMAPINFOHEADER>(),
                        biWidth = renderW,
                        biHeight = -bandH, // top-down
                        biPlanes = 1,
                        biBitCount = 32,
                    };
                    var destY = place.Y + (int)Math.Round(top * (dev.DpiY / (double)capY));
                    var destH = (int)Math.Round(bandH * (dev.DpiY / (double)capY));
                    var buffer = Pdfium.FPDFBitmap_GetBuffer(bitmap);
                    if (Win32Printing.StretchDIBits(hdc, place.X, destY, place.Width, destH, 0, 0, renderW, bandH, buffer, ref header,
                            Win32Printing.DIB_RGB_COLORS, Win32Printing.SRCCOPY) == 0)
                        throw Win32Printing.LastError("StretchDIBits");
                }
                finally
                {
                    lock (Pdfium.Gate) Pdfium.FPDFBitmap_Destroy(bitmap);
                }
            }
        }
        finally
        {
            lock (Pdfium.Gate) Pdfium.FPDF_ClosePage(page);
        }

        if (Win32Printing.EndPage(hdc) <= 0) throw Win32Printing.LastError("EndPage");
    }

    private static DeviceGeometry ReadGeometry(IntPtr hdc) => new(
        Win32Printing.GetDeviceCaps(hdc, Win32Printing.HORZRES),
        Win32Printing.GetDeviceCaps(hdc, Win32Printing.VERTRES),
        Win32Printing.GetDeviceCaps(hdc, Win32Printing.PHYSICALWIDTH),
        Win32Printing.GetDeviceCaps(hdc, Win32Printing.PHYSICALHEIGHT),
        Win32Printing.GetDeviceCaps(hdc, Win32Printing.PHYSICALOFFSETX),
        Win32Printing.GetDeviceCaps(hdc, Win32Printing.PHYSICALOFFSETY),
        Math.Max(1, Win32Printing.GetDeviceCaps(hdc, Win32Printing.LOGPIXELSX)),
        Math.Max(1, Win32Printing.GetDeviceCaps(hdc, Win32Printing.LOGPIXELSY)));

    /// <summary>
    /// A copy of the printer's default DEVMODE with the FDO paper applied, if the driver supports it.
    /// FDO's <c>printWithFDPM</c> always sends A4, so unsupported sizes are left at the printer default
    /// rather than forced onto a label printer.
    /// </summary>
    private IntPtr BuildDevMode(PrinterInfo printer, PdfPrintSettings settings)
    {
        if (!Win32Printing.OpenPrinter(printer.Name, out var handle, IntPtr.Zero)) throw Win32Printing.LastError($"OpenPrinter({printer.Name})");
        try
        {
            var size = Win32Printing.DocumentProperties(IntPtr.Zero, handle, printer.Name, IntPtr.Zero, IntPtr.Zero, 0);
            if (size <= 0) return IntPtr.Zero;
            var dm = Marshal.AllocHGlobal(size);
            if (Win32Printing.DocumentProperties(IntPtr.Zero, handle, printer.Name, dm, IntPtr.Zero, Win32Printing.DM_OUT_BUFFER) < 0)
            {
                Marshal.FreeHGlobal(dm);
                return IntPtr.Zero;
            }

            var paper = settings.ApplyPaper ? PaperMap.Map(settings.Paper) : null;
            if (paper is { } p && Supports(printer, p.Code))
            {
                var fields = (uint)Marshal.ReadInt32(dm, Win32Printing.DevModeFieldsOffset) | Win32Printing.DM_PAPERSIZE;
                Marshal.WriteInt16(dm, Win32Printing.DevModePaperSizeOffset, p.Code);
                if (p.Code == PaperMap.DmpaperUser)
                {
                    Marshal.WriteInt16(dm, Win32Printing.DevModePaperLengthOffset, p.LengthTenthMm);
                    Marshal.WriteInt16(dm, Win32Printing.DevModePaperWidthOffset, p.WidthTenthMm);
                    fields |= Win32Printing.DM_PAPERLENGTH | Win32Printing.DM_PAPERWIDTH;
                }
                Marshal.WriteInt32(dm, Win32Printing.DevModeFieldsOffset, (int)fields);
                Win32Printing.DocumentProperties(IntPtr.Zero, handle, printer.Name, dm, dm, Win32Printing.DM_IN_BUFFER | Win32Printing.DM_OUT_BUFFER);
            }
            else if (paper is not null)
            {
                logger.LogDebug("{Printer} does not list paper {Paper}; using its default stock", printer.Name, settings.Paper);
            }
            return dm;
        }
        finally
        {
            Win32Printing.ClosePrinter(handle);
        }
    }

    private bool Supports(PrinterInfo printer, short code)
    {
        try
        {
            var codes = catalog.GetPaperCodes(printer);
            // Custom sizes: drivers that accept them list DMPAPER_USER, or (thermal drivers) accept them anyway.
            return codes.Contains(code) || (code == PaperMap.DmpaperUser && codes.Count == 0);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
