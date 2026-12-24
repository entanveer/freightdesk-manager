using System.Text;
using FreightDesk.Manager.Core.V0;
using FreightDesk.Manager.Mac.App;
using FreightDesk.Manager.Mac.Printing;
using FreightDesk.Manager.Printing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FreightDesk.Manager.Mac.Tests;

/// <summary>Answers for the macOS tools, and a record of what was run.</summary>
internal sealed class FakeCommand(Func<string, string> answer) : ICommand
{
    public List<string> Runs { get; } = [];

    public string Run(string file, IReadOnlyList<string> args, CancellationToken ct = default)
    {
        var line = Path.GetFileName(file) + " " + string.Join(' ', args);
        Runs.Add(line);
        return answer(line);
    }
}

public class PrintingTests
{
    private const string Queues = "Zebra_ZD421 accepting requests since Thu Dec 24 10:00:00 2026\n\tReady to print\nHP_LaserJet_M404 akzeptiert Anfragen seit Do 24 Dez\n";
    private const string ZebraOptions = "Resolution/Resolution: *203dpi 300dpi\nPageSize/Media Size: w162h90 *w288h432 w288h360 Custom.WIDTHxHEIGHT\n";
    private const string HpOptions = "PageSize/Paper Size: Legal *Letter A4 4x6\n";

    private static string Answer(string line) => line switch
    {
        "lpstat -a" => Queues,
        "lpoptions -p Zebra_ZD421 -l" => ZebraOptions,
        "lpoptions -p HP_LaserJet_M404 -l" => HpOptions,
        _ when line.StartsWith("lp -d", StringComparison.Ordinal) => "request id is Zebra_ZD421-12 (1 file(s))",
        _ => throw new IOException("unexpected: " + line),
    };

    private static CupsCatalog Catalog(FakeCommand c) => new(c, TimeProvider.System, NullLogger<CupsCatalog>.Instance);

    [Fact]
    public void Printers_are_listed_with_spaces_and_found_under_either_name()
    {
        var catalog = Catalog(new FakeCommand(Answer));
        Assert.Equal(["Zebra ZD421", "HP LaserJet M404"], catalog.GetPrinterNames());
        Assert.Equal("Zebra_ZD421", catalog.Resolve("Zebra ZD421")!.Port);
        Assert.Equal("Zebra_ZD421", catalog.Resolve("zebra_zd421")!.Port);
        Assert.Null(catalog.Resolve("Brother"));
        Assert.Equal(["Legal", "Letter", "A4", "4x6"], catalog.GetPaperNames("HP LaserJet M404"));
        Assert.Null(catalog.GetPaperNames("Brother"));
    }

    [Fact]
    public void No_printers_is_an_empty_list_not_an_error()
    {
        Assert.Empty(Catalog(new FakeCommand(_ => throw new IOException("lpstat: No destinations added."))).GetPrinterNames());
    }

    [Theory]
    [InlineData("4x6", ZebraOptions, "w288h432")]
    [InlineData("4x6", HpOptions, "4x6")]
    [InlineData("4x6", "PageSize/Media Size: *w162h90 Custom.WIDTHxHEIGHT\n", "Custom.4x6in")]
    [InlineData("4x6", "PageSize/Media Size: *Letter\n", null)]
    [InlineData("8x11", HpOptions, "Letter")]
    [InlineData("8x11", ZebraOptions, null)]
    [InlineData("A4", HpOptions, null)] // FDO sends A4 for every document: the printer's own default is used
    [InlineData("", HpOptions, null)]
    [InlineData("4x6", "", null)]
    public void Paper_becomes_the_queues_own_name(string paper, string options, string? expected) =>
        Assert.Equal(expected, CupsOptions.ChooseMedia(paper, CupsOptions.PaperChoices(options)));

    [Theory]
    [InlineData("parcel_label", "4x6", "fit-to-page")]
    [InlineData("parcel_label", "8x11", "print-scaling=none")] // a 4x6 label on Letter keeps its size so the barcode scans
    [InlineData("ltl_labels", "8x11", "fit-to-page")]
    public void Labels_get_the_same_layout_as_on_windows(string type, string paper, string expected)
    {
        var settings = new PdfPrintSettings(paper, LayoutRules.DefaultMode(type, paper), RotationSetting.Auto, true, 600, "Job; rm -rf /");
        var args = CupsOptions.LpArguments("Zebra_ZD421", "/tmp/0.pdf", settings, "w288h432");
        Assert.Equal(["-d", "Zebra_ZD421", "-t", "Job; rm -rf /", "-o", "media=w288h432", "-o", expected, "/tmp/0.pdf"], args);
    }

    [Fact]
    public void Every_file_is_sent_and_a_failure_is_reported()
    {
        var ok = new FakeCommand(Answer);
        var settings = new PdfPrintSettings("4x6", LayoutMode.Fit, RotationSetting.R90, true, 600, "x");
        var printer = Catalog(ok).Resolve("Zebra ZD421")!;
        new CupsPdfPrinter(ok, NullLogger<CupsPdfPrinter>.Instance).Print(printer, ["/a.pdf", "/b.pdf"], settings, CancellationToken.None);
        Assert.Equal(["/a.pdf", "/b.pdf"], ok.Runs.Where(r => r.StartsWith("lp -d", StringComparison.Ordinal)).Select(r => r.Split(' ')[^1]));
        Assert.Contains(ok.Runs, r => r.Contains("orientation-requested=4", StringComparison.Ordinal));

        var broken = new FakeCommand(l => l.StartsWith("lp -d", StringComparison.Ordinal) ? throw new IOException("lp failed") : Answer(l));
        Assert.Throws<IOException>(() => new CupsPdfPrinter(broken, NullLogger<CupsPdfPrinter>.Instance).Print(printer, ["/a.pdf"], settings, CancellationToken.None));
    }

    [Fact]
    public void Test_page_is_a_readable_pdf()
    {
        var pdf = Encoding.ASCII.GetString(TestPage.CreatePdf([@"Printer: Dock (3) \ Zebra", "Printed: 3:04\u202fPM 日本"]));
        Assert.StartsWith("%PDF-1.4", pdf, StringComparison.Ordinal);
        Assert.Contains(@"Dock \(3\) \\ Zebra", pdf, StringComparison.Ordinal);
        Assert.Contains("3:04 PM ??", pdf, StringComparison.Ordinal);
        var xref = int.Parse(pdf.Split("startxref\n")[1].Split('\n')[0], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("xref", pdf.Substring(xref, 4));
        for (var i = 1; i <= 5; i++) // every offset points at its object
        {
            var offset = int.Parse(pdf[xref..].Split('\n')[2 + i][..10], System.Globalization.CultureInfo.InvariantCulture);
            Assert.StartsWith($"{i} 0 obj", pdf[offset..], StringComparison.Ordinal);
        }
    }
}
