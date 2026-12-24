using System.Globalization;
using System.Text;
using FreightDesk.Manager.Mac.Printing;
using FreightDesk.Manager.Printing;
using FreightDesk.Manager.Tray;
using Microsoft.Extensions.Logging.Abstractions;

namespace FreightDesk.Manager.Mac.App;

/// <summary>Prints a one-page test page through the same path as labels.</summary>
internal static class TestPage
{
    public static void Print(string printer)
    {
        var command = new SystemCommand();
        var info = new CupsCatalog(command, TimeProvider.System, NullLogger<CupsCatalog>.Instance).Resolve(printer)
            ?? throw new IOException($"{printer} is not installed on this Mac.");
        var file = Path.Combine(Path.GetTempPath(), $"freightdesk-test-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(file, CreatePdf(["Printer: " + printer, "Printed: " + DateTime.Now.ToString("g", CultureInfo.CurrentCulture),
                "Computer: " + Environment.MachineName, "Version: " + AppInfo.Version]));
            new CupsPdfPrinter(command, NullLogger<CupsPdfPrinter>.Instance).Print(info, [file],
                new PdfPrintSettings("", LayoutMode.Fit, RotationSetting.Auto, false, 600, "FreightDesk Manager test page"), CancellationToken.None);
        }
        finally
        {
            File.Delete(file); // lp has its own copy
        }
    }

    public static string? DefaultPrinter()
    {
        try
        {
            // "system default destination: Zebra_ZD420"; the words before the colon are translated.
            var text = new SystemCommand().Run("/usr/bin/lpstat", ["-d"]).Trim();
            var colon = text.LastIndexOf(':');
            return colon < 0 ? null : text[(colon + 1)..].Trim().Replace('_', ' ');
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>A 4 x 6 inch page with a frame; larger paper scales it up.</summary>
    internal static byte[] CreatePdf(IReadOnlyList<string> lines)
    {
        var body = new StringBuilder("2 w 18 18 252 396 re S BT /F1 20 Tf 36 370 Td (FreightDesk Manager) Tj /F1 11 Tf 0 -34 Td (Test page) Tj");
        foreach (var line in lines) body.Append(CultureInfo.InvariantCulture, $" 0 -20 Td ({Escape(line)}) Tj");
        body.Append(" 0 -40 Td (If you can read this, the printer works.) Tj ET");
        string[] objects =
        [
            "<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 288 432]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>>>",
            $"<</Length {body.Length}>>\nstream\n{body}\nendstream",
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
        ];
        var pdf = new StringBuilder("%PDF-1.4\n");
        var xref = new StringBuilder("0000000000 65535 f \n");
        for (var i = 0; i < objects.Length; i++)
        {
            xref.Append(CultureInfo.InvariantCulture, $"{pdf.Length:D10} 00000 n \n");
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var start = pdf.Length;
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n{xref}trailer\n<</Size {objects.Length + 1}/Root 1 0 R>>\nstartxref\n{start}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    /// <summary>The built-in PDF font covers plain ASCII only.</summary>
    private static string Escape(string text)
    {
        var s = string.Concat(text.Select(c => c is >= ' ' and <= '~' ? c : c is '\u202f' or '\u00a0' ? ' ' : '?'));
        s = s.Length > 42 ? s[..41] + "." : s;
        return s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal);
    }
}
