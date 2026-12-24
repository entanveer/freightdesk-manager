using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Scales.Parsing;
using static FreightDesk.Manager.Scales.Tests.Frames;

namespace FreightDesk.Manager.Scales.Tests;

public class FrameSplitterTests
{
    [Fact]
    public void Splits_on_cr_lf_etx_and_resyncs_on_stx()
    {
        var frames = new List<string>();
        var s = new FrameSplitter();
        s.Push(Bytes("garbage\u0002AB"), frames);
        s.Push(Bytes("C\r\n  1.25lb\r\n00\r\u0003x"), frames);
        Assert.Equal(["ABC", "  1.25lb", "00"], frames);
    }

    [Fact]
    public void Overlong_frames_are_dropped()
    {
        var frames = new List<string>();
        var s = new FrameSplitter();
        s.Push(Bytes(new string('9', 300) + "\r12.5 lb\r"), frames);
        Assert.Equal(["12.5 lb"], frames);
        Assert.Equal(1, s.OverflowCount);
    }

    [Fact]
    public void Seven_bit_lines_mask_the_parity_bit()
    {
        var frames = new List<string>();
        new FrameSplitter(mask7Bit: true).Push([0x02, 0xAC, 0xA0, 0x20, (byte)'1', 0x8D], frames);
        Assert.Equal(",  1", Assert.Single(frames));
    }
}

public class StatusWordParserTests
{
    private static RawReading Parse(string wire)
    {
        var r = new StatusWordParser().Parse(Body(wire));
        Assert.Equal(ParseKind.Reading, r.Kind);
        return r.Reading!;
    }

    [Fact]
    public void Toledo_continuous_stable_gross_lb()
    {
        var r = Parse(StatusWord(1250, decimals: 2));
        Assert.Equal(12.50m, r.Value);
        Assert.Equal(2, r.Decimals);
        Assert.Equal(WeightUnit.Lb, r.Unit);
        Assert.Equal(ScaleStatus.Stable, r.Status);
        Assert.Equal(WeightKind.Gross, r.Kind);
        Assert.Equal(0.01m, r.Resolution);
        Assert.True(r.HasDeviceStatus);
    }

    [Fact]
    public void Fairbanks_format_with_suppressed_leading_zeros()
    {
        var r = Parse(StatusWord(1250, decimals: 2, suppressZeros: true));
        Assert.Equal(12.50m, r.Value);
    }

    [Fact]
    public void Fairbanks_ltl_floor_scale_counting_by_5_lb()
    {
        var r = Parse(StatusWord(12345, decimals: 0, incrementBy: 5, suppressZeros: true));
        Assert.Equal(12345m, r.Value);
        Assert.Equal(0, r.Decimals);
        Assert.Equal(5m, r.Resolution);
    }

    [Fact]
    public void Multiplier_codes_X0_and_X00()
    {
        // Decimal code 1 = ×10, code 0 = ×100 (Appendix II.B status word A).
        var tens = new StatusWordParser().Parse(")  " + "  1234" + "     0"); // A = 0x20|0x08|1
        Assert.Equal(12340m, tens.Reading!.Value);
        var hundreds = new StatusWordParser().Parse("(  " + "    12" + "     0"); // A = 0x20|0x08|0
        Assert.Equal(1200m, hundreds.Reading!.Value);
    }

    [Theory]
    [InlineData(true, false, false, false, ScaleStatus.Motion)]
    [InlineData(false, true, false, false, ScaleStatus.OverWeight)]
    [InlineData(false, false, true, false, ScaleStatus.RequiresRezero)]
    public void Status_bits(bool motion, bool over, bool powerUp, bool unused, ScaleStatus expected)
    {
        _ = unused;
        Assert.Equal(expected, Parse(StatusWord(500, motion: motion, over: over, powerUp: powerUp)).Status);
    }

    [Fact]
    public void Net_negative_kg_and_checksum()
    {
        var r = Parse(StatusWord(250, decimals: 3, net: true, negative: true, kg: true, checksum: true));
        Assert.Equal(-0.250m, r.Value);
        Assert.Equal(WeightUnit.Kg, r.Unit);
        Assert.Equal(WeightKind.Net, r.Kind);
    }

    [Theory]
    [InlineData("ST,GS,+0012.50lb")]
    [InlineData("  12.50 lb G")]
    [InlineData("S S      1.250 kg")]
    [InlineData(",  12 50     0")]
    [InlineData(",  ABCDEF     0")]
    public void Rejects_other_formats(string frame) =>
        Assert.Equal(ParseKind.NoMatch, new StatusWordParser().Parse(frame).Kind);
}

public class SmaParserTests
{
    private static ParseResult Parse(string frame) => new SmaParser().Parse(frame);

    [Theory]
    [InlineData(" 1G      12.50lb ", 12.50, ScaleStatus.Stable, WeightKind.Gross)]
    [InlineData(" 1GM     12.40lb ", 12.40, ScaleStatus.Motion, WeightKind.Gross)]
    [InlineData(" 1N     1240.5lb ", 1240.5, ScaleStatus.Stable, WeightKind.Net)]
    [InlineData("Z1G       0.00lb ", 0, ScaleStatus.Zero, WeightKind.Gross)]
    [InlineData("U1G      -0.20lb ", -0.20, ScaleStatus.UnderZero, WeightKind.Gross)]
    [InlineData("O1G    1600.00lb ", 1600, ScaleStatus.OverWeight, WeightKind.Gross)]
    [InlineData(" 1G       2.500kg ", 2.5, ScaleStatus.Stable, WeightKind.Gross)]
    public void Standard_response(string frame, double value, ScaleStatus status, WeightKind kind)
    {
        var r = Parse(frame);
        Assert.Equal(ParseKind.Reading, r.Kind);
        Assert.Equal((decimal)value, r.Reading!.Value);
        Assert.Equal(status, r.Reading.Status);
        Assert.Equal(kind, r.Reading.Kind);
    }

    [Theory]
    [InlineData("E1G ----------lb ", ScaleStatus.RequiresRezero)]
    [InlineData("T1G ----------lb ", ScaleStatus.Fault)]
    public void Error_conditions(string frame, ScaleStatus status) => Assert.Equal(status, Parse(frame).Reading!.Status);

    [Theory]
    [InlineData("12.50 lb")]
    [InlineData("S S      1.250 kg")]
    [InlineData(" 1X      12.50lb ")]
    public void Rejects_other_formats(string frame) => Assert.Equal(ParseKind.NoMatch, Parse(frame).Kind);
}

public class NciParserTests
{
    [Fact]
    public void Weight_line_then_status_line()
    {
        var p = new NciParser();
        Assert.Equal(ParseKind.Pending, p.Parse("  1.25lb").Kind);
        var r = p.Parse("00");
        Assert.Equal(ParseKind.Reading, r.Kind);
        Assert.Equal(1.25m, r.Reading!.Value);
        Assert.Equal(ScaleStatus.Stable, r.Reading.Status);
        Assert.True(r.Reading.HasDeviceStatus);
    }

    [Theory]
    [InlineData("10", ScaleStatus.Motion)]   // byte 1 bit 0
    [InlineData("20", ScaleStatus.Zero)]     // byte 1 bit 1
    [InlineData("02", ScaleStatus.OverWeight)]
    [InlineData("01", ScaleStatus.UnderZero)]
    [InlineData("08", ScaleStatus.RequiresCalibration)]
    [InlineData("40", ScaleStatus.Fault)]    // RAM error
    public void Status_bytes(string status, ScaleStatus expected)
    {
        var p = new NciParser();
        p.Parse("  1.25lb");
        Assert.Equal(expected, p.Parse(status).Reading!.Status);
    }

    [Fact]
    public void Over_capacity_line()
    {
        var p = new NciParser();
        Assert.Equal(ParseKind.Pending, p.Parse("^^^^^^lb").Kind);
        Assert.Equal(ScaleStatus.OverWeight, p.Parse("02").Reading!.Status);
    }

    [Fact]
    public void Status_without_weight_is_ignored() => Assert.Equal(ParseKind.Ignored, new NciParser().Parse("00").Kind);
}

public class SicsParserTests
{
    [Theory]
    [InlineData("S S      1.250 kg", 1.250, ScaleStatus.Stable)]
    [InlineData("S D      1.248 kg", 1.248, ScaleStatus.Motion)]
    [InlineData("S S     12.40 lb", 12.40, ScaleStatus.Stable)]
    public void Weight(string frame, double value, ScaleStatus status)
    {
        var r = new SicsParser().Parse(frame);
        Assert.Equal((decimal)value, r.Reading!.Value);
        Assert.Equal(status, r.Reading.Status);
    }

    [Fact]
    public void Conditions()
    {
        var p = new SicsParser();
        Assert.Equal(ParseKind.Ignored, p.Parse("S I").Kind);
        Assert.Equal(ScaleStatus.OverWeight, p.Parse("S +").Reading!.Status);
        Assert.Equal(ScaleStatus.UnderZero, p.Parse("S -").Reading!.Status);
        Assert.Equal(ParseKind.Ignored, p.Parse("ES").Kind);
        Assert.Equal(ParseKind.NoMatch, p.Parse("12.5 lb").Kind);
    }
}

public class GenericParserTests
{
    private static RawReading Parse(string frame, GenericParserOptions? o = null)
    {
        var r = new GenericParser(o).Parse(frame);
        Assert.Equal(ParseKind.Reading, r.Kind);
        return r.Reading!;
    }

    [Fact]
    public void St_gs_line()
    {
        var r = Parse("ST,GS,+0012.50lb");
        Assert.Equal(12.50m, r.Value);
        Assert.Equal(WeightUnit.Lb, r.Unit);
        Assert.Equal(WeightKind.Gross, r.Kind);
        Assert.Equal(ScaleStatus.Stable, r.Status);
    }

    [Fact]
    public void Us_means_motion() => Assert.Equal(ScaleStatus.Motion, Parse("US,GS,+0012.48lb").Status);

    [Fact]
    public void Plain_line_without_status_uses_software_stability()
    {
        var r = Parse("   12.5 lb G");
        Assert.Equal(12.5m, r.Value);
        Assert.False(r.HasDeviceStatus);
        Assert.Equal(WeightKind.Gross, r.Kind);
    }

    [Fact]
    public void Cardinal_738_scoreboard()
    {
        var stable = Parse("+001250  lb G  ");
        Assert.Equal(1250m, stable.Value);
        Assert.Equal(WeightUnit.Lb, stable.Unit);
        Assert.Equal(ScaleStatus.Motion, Parse("+001250M lb G  ").Status);
        Assert.Equal(ScaleStatus.OverWeight, Parse("+001250O lb G  ").Status);
    }

    [Fact]
    public void Weightronix()
    {
        var r = Parse(" G  12.50 lb");
        Assert.Equal(12.50m, r.Value);
        Assert.Equal(WeightKind.Gross, r.Kind);
        Assert.Equal(ScaleStatus.Motion, Parse(" m  12.50 lb").Status);
    }

    [Fact]
    public void Condec_glued_unit_kind_motion()
    {
        var r = Parse("  1250.0LGM");
        Assert.Equal(1250.0m, r.Value);
        Assert.Equal(WeightUnit.Lb, r.Unit);
        Assert.Equal(WeightKind.Gross, r.Kind);
        Assert.Equal(ScaleStatus.Motion, r.Status);
        Assert.Equal(WeightUnit.Kg, Parse("   567.5KN ").Unit);
    }

    [Fact]
    public void Gross_tare_net_on_one_line_picks_gross_by_default_or_net_when_configured()
    {
        const string line = "G 1250 lb T 50 lb N 1200 lb";
        Assert.Equal(1250m, Parse(line).Value);
        Assert.Equal(1200m, Parse(line, new GenericParserOptions { Prefer = WeightKind.Net }).Value);
        Assert.Equal(1200m, Parse("T 50 lb N 1200 lb").Value); // tare is never reported
    }

    [Fact]
    public void Gram_versus_gross()
    {
        Assert.Equal(WeightUnit.G, Parse("1250 g").Unit);
        Assert.Equal(WeightKind.Gross, Parse("1250 lb G").Kind);
    }

    [Fact]
    public void Decimal_comma_when_configured()
    {
        var r = Parse("1,25 kg", new GenericParserOptions { DecimalComma = true });
        Assert.Equal(1.25m, r.Value);
        Assert.Equal(2, r.Decimals);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello world")]
    [InlineData("1 2 3 4 5 6")]
    [InlineData("Ticket No Date Time Operator")]
    public void Rejects_non_weight_lines(string frame) => Assert.Equal(ParseKind.NoMatch, new GenericParser().Parse(frame).Kind);
}

public class RegexParserTests
{
    [Fact]
    public void Named_groups()
    {
        var p = new RegexParser(new RegexParserOptions { Pattern = @"^WT:(?<status>\w+)\s+(?<sign>[-+])?(?<value>\d+\.\d+)\s*(?<unit>kg|lb)$" });
        var r = p.Parse("WT:ST +12.34 kg");
        Assert.Equal(12.34m, r.Reading!.Value);
        Assert.Equal(WeightUnit.Kg, r.Reading.Unit);
        Assert.Equal(ScaleStatus.Stable, r.Reading.Status);
        Assert.Equal(ScaleStatus.Motion, p.Parse("WT:M -1.00 kg").Reading!.Status);
    }

    [Fact]
    public void Pattern_must_have_value_group() =>
        Assert.Throws<ArgumentException>(() => new RegexParser(new RegexParserOptions { Pattern = @"\d+" }));
}

public class PresetTests
{
    [Fact]
    public void Fairbanks_preset_reads_every_fairbanks_output_format()
    {
        var formats = new[]
        {
            Body(StatusWord(1250, suppressZeros: true)), // FAIRBANKS
            Body(StatusWord(1250)),                       // Toledo
        };
        foreach (var frame in formats)
        {
            var p = ScaleProtocols.Get(ScaleProtocols.Fairbanks).CreateParser(null);
            Assert.Equal(12.50m, p.Parse(frame).Reading!.Value);
        }

        Assert.Equal(1250m, ScaleProtocols.Get(ScaleProtocols.Fairbanks).CreateParser(null).Parse("+001250  lb G  ").Reading!.Value); // Cardinal
        Assert.Equal(12.50m, ScaleProtocols.Get(ScaleProtocols.Fairbanks).CreateParser(null).Parse(" G  12.50 lb").Reading!.Value);  // Weightronix
        Assert.Equal(1250.0m, ScaleProtocols.Get(ScaleProtocols.Fairbanks).CreateParser(null).Parse("  1250.0LG ").Reading!.Value); // Condec
        Assert.Equal(12.50m, ScaleProtocols.Get(ScaleProtocols.Fairbanks).CreateParser(null).Parse(" 1G      12.50lb ").Reading!.Value); // SMA
    }

    [Fact]
    public void Only_read_only_requests_exist()
    {
        foreach (var name in ScaleProtocols.All.Where(n => n is not (ScaleProtocols.Auto or ScaleProtocols.Regex)))
        {
            var req = ScaleProtocols.Get(name).DefaultRequest;
            Assert.True(req.Length == 0 || req.SequenceEqual(ScaleProtocols.PollW) || req.SequenceEqual(ScaleProtocols.PollSicsImmediate),
                $"{name} sends {EscapedBytes.Describe(req)}");
        }
    }

    [Theory]
    [InlineData(@"W\r", new byte[] { 0x57, 0x0D })]
    [InlineData(@"SI\r\n", new byte[] { 0x53, 0x49, 0x0D, 0x0A })]
    [InlineData(@"\x05", new byte[] { 0x05 })]
    [InlineData("", new byte[0])]
    public void Escaped_poll_commands(string text, byte[] bytes) => Assert.Equal(bytes, EscapedBytes.Decode(text));

    [Fact]
    public void Composite_locks_then_unlocks_after_repeated_misses()
    {
        var c = new CompositeParser("t", new SicsParser(), new GenericParser());
        Assert.Equal(1.25m, c.Parse("S S 1.25 kg").Reading!.Value);
        Assert.Equal("sics", c.Locked!.Name);
        for (var i = 1; i < CompositeParser.UnlockAfter; i++)
        {
            Assert.Equal(ParseKind.NoMatch, c.Parse("12.5 lb").Kind);
            Assert.Equal("sics", c.Locked!.Name);
        }
        // The 10th miss releases the lock and the frame is re-read by the parser that matches.
        Assert.Equal(12.5m, c.Parse("12.5 lb").Reading!.Value);
        Assert.Equal("generic", c.Locked!.Name);
    }
}
