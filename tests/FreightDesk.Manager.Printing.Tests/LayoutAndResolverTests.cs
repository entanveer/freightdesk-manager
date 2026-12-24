namespace FreightDesk.Manager.Printing.Tests;

public class PrinterNameResolverTests
{
    private static readonly string[] Installed = ["ZDesigner ZD420-203dpi ZPL", "HP LaserJet Pro M404", @"\\printsrv\Dock Zebra"];

    [Theory]
    [InlineData("ZDesigner ZD420-203dpi ZPL", "ZDesigner ZD420-203dpi ZPL")]
    [InlineData("  zdesigner zd420-203dpi zpl ", "ZDesigner ZD420-203dpi ZPL")]
    [InlineData("HP_LaserJet_Pro_M404", "HP LaserJet Pro M404")]
    [InlineData("HPLaserJetProM404", "HP LaserJet Pro M404")]
    [InlineData(@"\\printsrv\Dock Zebra", @"\\printsrv\Dock Zebra")]
    [InlineData("Brother", null)]
    [InlineData("", null)]
    public void Resolves_with_electron_rules(string requested, string? expected) =>
        Assert.Equal(expected, PrinterNameResolver.Resolve(requested, Installed));

    [Fact]
    public void Exact_match_wins_over_normalised()
    {
        string[] printers = ["Zebra 1", "zebra 1"];
        Assert.Equal("zebra 1", PrinterNameResolver.Resolve("zebra 1", printers));
    }
}

public class LayoutTests
{
    // 4x6 thermal at 203 dpi, full-bleed printable area.
    private static readonly DeviceGeometry Zebra = new(812, 1218, 812, 1218, 0, 0, 203, 203);

    // Letter laser at 600 dpi with 1/6" unprintable margins.
    private static readonly DeviceGeometry Laser = new(4900, 6400, 5100, 6600, 100, 100, 600, 600);

    [Fact]
    public void Four_by_six_label_fills_a_four_by_six_printer()
    {
        var p = LayoutCalculator.Compute(288, 432, Zebra, LayoutMode.Fit, RotationSetting.Auto);
        Assert.Equal(0, p.PdfiumRotate);
        Assert.Equal(812, p.Width);
        Assert.InRange(p.Height, 1216, 1218);
    }

    [Fact]
    public void Landscape_label_is_rotated_onto_a_portrait_roll()
    {
        var p = LayoutCalculator.Compute(432, 288, Zebra, LayoutMode.Fit, RotationSetting.Auto);
        Assert.Equal(1, p.PdfiumRotate);
        Assert.Equal(812, p.Width);
    }

    [Fact]
    public void Letter_bol_fits_centered_on_letter()
    {
        var p = LayoutCalculator.Compute(612, 792, Laser, LayoutMode.Fit, RotationSetting.Auto);
        Assert.Equal(0, p.PdfiumRotate);
        Assert.Equal(4900, p.Width);
        Assert.Equal((6400 - p.Height) / 2, p.Y);
    }

    [Fact]
    public void Parcel_label_on_letter_is_actual_size_top_left_with_quarter_inch_margin()
    {
        Assert.Equal(LayoutMode.Actual, LayoutRules.DefaultMode("ups_parcel_label", "8x11"));
        var p = LayoutCalculator.Compute(288, 432, Laser, LayoutMode.Actual, RotationSetting.Auto);
        Assert.Equal(150 - 100, p.X); // 0.25" = 150 px at 600 dpi, minus the 100 px hardware offset
        Assert.Equal(50, p.Y);
        Assert.Equal(2400, p.Width);  // 4" at 600 dpi
        Assert.Equal(3600, p.Height); // 6"
    }

    [Fact]
    public void Actual_size_that_does_not_fit_falls_back_to_fit()
    {
        var p = LayoutCalculator.Compute(612, 792, Zebra, LayoutMode.Actual, RotationSetting.R0);
        Assert.True(p.Width <= Zebra.PrintableWidth && p.Height <= Zebra.PrintableHeight);
    }

    [Theory]
    [InlineData("parcel_label", "4x6", LayoutMode.Fit)]
    [InlineData("parcel_label", "A4", LayoutMode.Fit)]
    [InlineData("parcel_label", "", LayoutMode.Fit)]
    [InlineData("ltl_labels", "8x11", LayoutMode.Fit)]
    [InlineData("fedex_parcel_label", "8x11", LayoutMode.Actual)]
    [InlineData("parcel_address_label", "8x11", LayoutMode.Actual)]
    public void Default_modes_per_label_type_and_paper(string label, string paper, LayoutMode mode) =>
        Assert.Equal(mode, LayoutRules.DefaultMode(label, paper));

    [Fact]
    public void Paper_mapping()
    {
        Assert.Equal(((short)256, (short)1016, (short)1524), PaperMap.Map("4x6"));
        Assert.Equal(PaperMap.DmpaperLetter, PaperMap.Map("8x11")!.Value.Code);
        Assert.Equal(PaperMap.DmpaperA4, PaperMap.Map("A4")!.Value.Code);
        Assert.Null(PaperMap.Map(""));
    }
}
