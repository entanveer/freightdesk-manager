namespace FreightDesk.Manager.Printing;

public enum LayoutMode { Fit, Actual, Fill }

public enum RotationSetting { Auto, R0, R90, R180, R270 }

/// <summary>What the printer DC reports (GetDeviceCaps), in device pixels.</summary>
public readonly record struct DeviceGeometry(
    int PrintableWidth, int PrintableHeight,
    int PhysicalWidth, int PhysicalHeight,
    int OffsetX, int OffsetY,
    int DpiX, int DpiY);

/// <summary>Where to draw a page on the printable area, in device pixels relative to the printable origin.</summary>
public readonly record struct Placement(int X, int Y, int Width, int Height, int PdfiumRotate);

/// <summary>Per-label-type defaults (plan §3.6.4, Q11 default) with per-printer overrides.</summary>
public static class LayoutRules
{
    private static readonly HashSet<string> ParcelLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "parcel_label", "ups_parcel_label", "fedex_parcel_label", "parcel_address_label",
    };

    public static LayoutMode DefaultMode(string labelType, string paper) =>
        ParcelLabels.Contains(labelType) && PaperMap.IsLetter(paper) ? LayoutMode.Actual : LayoutMode.Fit;
}

/// <summary>Pure layout math; unit-tested per label type × paper (plan §10.1).</summary>
public static class LayoutCalculator
{
    /// <summary>Margin for actual-size placement on Letter: 0.25 inch from the physical paper edge.</summary>
    public const double ActualMarginInches = 0.25;

    /// <param name="pageWidthPt">PDF page width in points (1/72 in), before rotation.</param>
    /// <param name="pageHeightPt">PDF page height in points.</param>
    public static Placement Compute(double pageWidthPt, double pageHeightPt, DeviceGeometry dev, LayoutMode mode, RotationSetting rotation)
    {
        if (pageWidthPt <= 0 || pageHeightPt <= 0) throw new ArgumentOutOfRangeException(nameof(pageWidthPt));

        var rotate = rotation switch
        {
            RotationSetting.R90 => 1, RotationSetting.R180 => 2, RotationSetting.R270 => 3,
            RotationSetting.R0 => 0,
            _ => AutoRotate(pageWidthPt, pageHeightPt, dev) ? 1 : 0,
        };
        var (wIn, hIn) = rotate % 2 == 1 ? (pageHeightPt / 72.0, pageWidthPt / 72.0) : (pageWidthPt / 72.0, pageHeightPt / 72.0);

        // Natural size of the page on this device.
        var naturalW = wIn * dev.DpiX;
        var naturalH = hIn * dev.DpiY;

        switch (mode)
        {
            case LayoutMode.Actual:
            {
                var marginX = (int)Math.Round(ActualMarginInches * dev.DpiX) - dev.OffsetX;
                var marginY = (int)Math.Round(ActualMarginInches * dev.DpiY) - dev.OffsetY;
                var x = Math.Max(0, marginX);
                var y = Math.Max(0, marginY);
                var w = (int)Math.Round(naturalW);
                var h = (int)Math.Round(naturalH);
                // If it does not fit at actual size, fall back to fit (never clip a barcode).
                if (x + w > dev.PrintableWidth || y + h > dev.PrintableHeight)
                    return Compute(pageWidthPt, pageHeightPt, dev, LayoutMode.Fit, rotate switch { 1 => RotationSetting.R90, 2 => RotationSetting.R180, 3 => RotationSetting.R270, _ => RotationSetting.R0 });
                return new Placement(x, y, w, h, rotate);
            }
            case LayoutMode.Fill:
                return new Placement(0, 0, dev.PrintableWidth, dev.PrintableHeight, rotate);
            default:
            {
                var scale = Math.Min(dev.PrintableWidth / naturalW, dev.PrintableHeight / naturalH);
                var w = Math.Max(1, (int)Math.Floor(naturalW * scale));
                var h = Math.Max(1, (int)Math.Floor(naturalH * scale));
                return new Placement((dev.PrintableWidth - w) / 2, (dev.PrintableHeight - h) / 2, w, h, rotate);
            }
        }
    }

    /// <summary>Rotate 90° when page and printable area have different orientations and rotating fits more of the page.</summary>
    private static bool AutoRotate(double pageW, double pageH, DeviceGeometry dev)
    {
        var pageLandscape = pageW > pageH * 1.02;
        var pagePortrait = pageH > pageW * 1.02;
        var areaW = dev.PrintableWidth / (double)dev.DpiX;
        var areaH = dev.PrintableHeight / (double)dev.DpiY;
        var areaLandscape = areaW > areaH * 1.02;
        var areaPortrait = areaH > areaW * 1.02;
        if (!((pageLandscape && areaPortrait) || (pagePortrait && areaLandscape))) return false;

        var straight = Math.Min(areaW / (pageW / 72), areaH / (pageH / 72));
        var turned = Math.Min(areaW / (pageH / 72), areaH / (pageW / 72));
        return turned > straight;
    }
}

/// <summary>FDO paper values to DEVMODE paper (plan §3.6.5).</summary>
public static class PaperMap
{
    public const short DmpaperLetter = 1;
    public const short DmpaperA4 = 9;
    public const short DmpaperUser = 256;

    public static bool IsLetter(string paper) => paper.Trim().ToLowerInvariant() is "8x11" or "letter" or "8.5x11";

    /// <summary>Returns the DEVMODE paper code and, for custom sizes, width/length in 0.1 mm. Null = leave the printer default.</summary>
    public static (short Code, short WidthTenthMm, short LengthTenthMm)? Map(string paper) => paper.Trim().ToLowerInvariant() switch
    {
        "4x6" => (DmpaperUser, 1016, 1524),
        "8x11" or "letter" or "8.5x11" => (DmpaperLetter, 0, 0),
        "a4" => (DmpaperA4, 0, 0),
        _ => null,
    };
}
