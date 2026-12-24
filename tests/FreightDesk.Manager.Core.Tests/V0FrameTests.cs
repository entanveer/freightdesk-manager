using FreightDesk.Manager.Core.V0;

namespace FreightDesk.Manager.Core.Tests;

/// <summary>Every frame shape sent by common_scripts.blade.php and PR 2335 (plan §1.5.1, §4.5).</summary>
public class V0FrameTests
{
    [Fact]
    public void PrintFileToFDPM_frame()
    {
        var frame = V0Frame.Parse("print,ZDesigner ZD420-203dpi ZPL,4x6,https://freightdesk.online/bol_labels/1Z999_pdf_small_label.pdf,parcel_label");
        Assert.True(V0PrintRequest.TryParse(frame, out var req));
        Assert.Equal("ZDesigner ZD420-203dpi ZPL", req!.Printer);
        Assert.Equal("4x6", req.Paper);
        Assert.Equal(["https://freightdesk.online/bol_labels/1Z999_pdf_small_label.pdf"], req.Urls);
        Assert.Equal("parcel_label", req.LabelType);
    }

    [Fact]
    public void Null_paper_name_becomes_an_empty_field()
    {
        // ["print", "Zebra", null, url, type].toString()
        Assert.True(V0PrintRequest.TryParse(V0Frame.Parse("print,Zebra,,https://x.test/a.pdf,ltl_labels"), out var req));
        Assert.Equal("", req!.Paper);
    }

    [Fact]
    public void PrintWithFDPM_always_sends_A4()
    {
        Assert.True(V0PrintRequest.TryParse(V0Frame.Parse("print,HP,A4,https://x.test/a.pdf,address_label_ltl"), out var req));
        Assert.Equal("A4", req!.Paper);
    }

    [Fact]
    public void Multiple_urls_and_commas_inside_a_url()
    {
        Assert.True(V0PrintRequest.TryParse(
            V0Frame.Parse("print,HP,8x11,https://x.test/a.pdf?x=1,2::https://x.test/b.pdf,pick_ticket"), out var req));
        Assert.Equal(["https://x.test/a.pdf?x=1,2", "https://x.test/b.pdf"], req!.Urls);
        Assert.Equal("pick_ticket", req.LabelType);
    }

    [Theory]
    [InlineData("print")]
    [InlineData("print,,4x6,https://x.test/a.pdf,parcel_label")]
    [InlineData("print,HP,4x6,,parcel_label")]
    [InlineData("print,HP,4x6")]
    public void Malformed_print_is_rejected(string text) =>
        Assert.False(V0PrintRequest.TryParse(V0Frame.Parse(text), out _));

    [Theory]
    [InlineData("", "")]
    [InlineData("loadprinters", "loadprinters")]
    [InlineData(" Initialize ", "Initialize")]
    [InlineData("stock,Zebra", "stock")]
    public void Command_is_the_trimmed_first_field(string text, string command) =>
        Assert.Equal(command, V0Frame.Parse(text).Command);

    [Theory]
    [InlineData("read_weight,COM5,9600,8,N,1", "COM5", "9600 8N1")]
    [InlineData("read_weight,COM5,9600,8,None,1", "COM5", "9600 8N1")] // scale.js default when nothing saved
    [InlineData("read_weight,com3,2400,7,E,1", "com3", "2400 7E1")]
    [InlineData("read_weight,COM3,19200,8,odd,2", "COM3", "19200 8O2")]
    [InlineData("read_weight,COM3", "COM3", "9600 8N1")]
    [InlineData("read_weight,COM3,4800,8,N,1,extra", "COM3", "4800 8N1")]
    public void Read_weight_frames(string text, string port, string line)
    {
        var req = V0ReadWeightRequest.TryParse(V0Frame.Parse(text), out var error);
        Assert.Null(error);
        Assert.Equal(port, req!.Port);
        Assert.Equal(line, req.Line.ToString());
    }

    [Theory]
    [InlineData("read_weight")]
    [InlineData("read_weight,,9600,8,N,1")]
    [InlineData("read_weight,COM5,9601,8,N,1")]
    [InlineData("read_weight,COM5,9600,6,N,1")]
    [InlineData("read_weight,COM5,9600,8,X,1")]
    [InlineData("read_weight,COM5,9600,8,N,3")]
    public void Bad_read_weight_frames(string text)
    {
        Assert.Null(V0ReadWeightRequest.TryParse(V0Frame.Parse(text), out var error));
        Assert.NotNull(error);
    }
}
