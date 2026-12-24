using System.Drawing.Printing;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace FreightDesk.Manager.Tray;

/// <summary>COM ports with their Device Manager names (e.g. "FreightDesk Virtual Scale (COM21)").</summary>
internal static partial class ComPortNames
{
    [GeneratedRegex(@"\((COM\d+)\)")]
    private static partial Regex ComRegex();

    public static Dictionary<string, string> Read()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'");
            foreach (var o in searcher.Get())
            {
                using (o)
                {
                    var name = o["Name"] as string;
                    if (name is null) continue;
                    var m = ComRegex().Match(name);
                    if (m.Success) map[m.Groups[1].Value] = name;
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            TrayLog.Info("COM port names unavailable: " + ex.Message);
        }
        return map;
    }
}

/// <summary>Prints a one-page FreightDesk test page from this user's session.</summary>
internal static class TestPage
{
    public static void Print(string printer)
    {
        using var doc = new PrintDocument();
        doc.PrinterSettings.PrinterName = printer;
        doc.DocumentName = "FreightDesk Manager test page";
        doc.PrintPage += (_, e) =>
        {
            var g = e.Graphics!;
            var x = e.MarginBounds.Left;
            var y = e.MarginBounds.Top;
            using var title = new Font("Segoe UI", 20, FontStyle.Bold);
            using var body = new Font("Segoe UI", 11);
            g.DrawString("FreightDesk Manager", title, Brushes.Black, x, y);
            y += 50;
            foreach (var line in new[]
            {
                "Test page",
                "Printer: " + printer,
                "Printed: " + DateTime.Now.ToString("F", CultureInfo.CurrentCulture),
                "Computer: " + Environment.MachineName,
                "Version: " + AppInfo.Version,
            })
            {
                g.DrawString(line, body, Brushes.Black, x, y);
                y += 26;
            }
            g.DrawRectangle(Pens.Black, x, y + 20, 288, 96); // 4 x 1.33 in at 72 dpi reference box
            g.DrawString("If you can read this, the printer works.", body, Brushes.Black, x + 10, y + 56);
            e.HasMorePages = false;
        };
        doc.Print();
    }

    public static string? DefaultPrinter()
    {
        try { return new PrinterSettings().PrinterName; }
        catch (Exception ex) when (ex is InvalidPrinterException or System.ComponentModel.Win32Exception) { return null; }
    }
}

