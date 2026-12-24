using Microsoft.Extensions.Logging.Abstractions;

namespace FreightDesk.Manager.Printing.Tests;

/// <summary>
/// Real PDFium + winspool + GDI path on this machine. "Microsoft Print to PDF" writes to the file
/// given in DOCINFO.lpszOutput, so no dialog appears. Skipped where that printer is not installed.
/// (The queue refuses this printer from the service; the test drives the renderer directly.)
/// </summary>
public class GdiSmokeTests
{
    [Fact]
    public void Renders_a_label_and_a_multi_page_document_through_gdi()
    {
        var catalog = new WinSpoolPrinterCatalog(TimeProvider.System, NullLogger<WinSpoolPrinterCatalog>.Instance);
        var printer = catalog.GetPrinters().FirstOrDefault(p => p.Driver.Contains("Microsoft Print To PDF", StringComparison.OrdinalIgnoreCase));
        if (printer is null) return; // not available on this machine

        Assert.Contains("Letter", catalog.GetPaperNames(printer.Name) ?? []);

        var dir = Path.Combine(Path.GetTempPath(), "fdm-gdi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var label = Path.Combine(dir, "label.pdf");
            var bol = Path.Combine(dir, "bol.pdf");
            File.WriteAllBytes(label, TestPdf.Create(288, 432));
            File.WriteAllBytes(bol, TestPdf.Create(612, 792, pages: 2));
            var output = Path.Combine(dir, "out.pdf");

            var gdi = new GdiPdfPrinter(catalog, NullLogger<GdiPdfPrinter>.Instance);
            gdi.Print(printer, [label, bol], new PdfPrintSettings("8x11", LayoutMode.Fit, RotationSetting.Auto, true, 300, "FreightDesk test", output),
                CancellationToken.None);

            Assert.True(File.Exists(output));
            Assert.True(LabelDownloader.LooksLikePdf(output));
            Assert.True(new FileInfo(output).Length > 1000);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
