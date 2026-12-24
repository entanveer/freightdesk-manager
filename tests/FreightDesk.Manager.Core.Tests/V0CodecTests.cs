using System.Text.Json;
using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Core.V0;

namespace FreightDesk.Manager.Core.Tests;

public class V0CodecTests
{
    [Fact]
    public void Ordinary_replies_are_byte_identical_to_electron()
    {
        Assert.Equal("{'command': 'print', 'data': 'File Successfully Printed'}", V0Replies.Print(true));
        Assert.Equal("{'command': 'print', 'data': 'print command executed'}", V0Replies.Print(false));
        Assert.Equal("{'command': 'loadprinters', 'data': {'Zebra ZP 450': 'Zebra ZP 450', 'HP LaserJet': 'HP LaserJet'}}",
            V0Replies.LoadPrinters(["Zebra ZP 450", "HP LaserJet"]));
        Assert.Equal("{'command': 'Initialize', 'data': None}", V0Replies.NoData("Initialize"));
        Assert.Equal("{'command': 'page'}", V0Replies.Internal());
    }

    public static TheoryData<string> AwkwardNames => new()
    {
        @"\\printsrv\Zebra 01",
        "Dock's printer",
        "Trailing quote'",
        "'Leading quote",
        "Two '' quotes",
        "Say \"hi\"",
        "None Printer",
        "PrinterNone",
        "False Alarm Zebra",
        "Ends with backslash\\",
        "Tab\there",
        "Ünïcødé 打印机",
        "Spaces  \", \", \"  trap",
    };

    [Theory]
    [MemberData(nameof(AwkwardNames))]
    public void Loadprinters_round_trips_through_every_fdo_parser(string name)
    {
        var reply = V0Replies.LoadPrinters([name, "Plain"]);
        foreach (var parse in FdoParsers.All())
        {
            var json = parse(reply);
            Assert.Equal("loadprinters", json.GetProperty("command").GetString());
            var keys = json.GetProperty("data").EnumerateObject().Select(p => p.Name).ToArray();
            Assert.Equal([name, "Plain"], keys);
        }
    }

    [Theory]
    [MemberData(nameof(AwkwardNames))]
    public void ToJson_decodes_loadprinters_for_local_clients(string name)
    {
        var json = JsonDocument.Parse(PyRepr.ToJson(V0Replies.LoadPrinters([name, "True Color", "Plain"]))).RootElement;
        Assert.Equal("loadprinters", json.GetProperty("command").GetString());
        Assert.Equal([name, "True Color", "Plain"], json.GetProperty("data").EnumerateObject().Select(p => p.Name).ToArray());
    }

    [Fact]
    public void ToJson_maps_python_literals_outside_strings_only()
    {
        var json = JsonDocument.Parse(PyRepr.ToJson("{'a': None, 'b': True, 'c': False, 'd': 'Nonesuch', 'e': [1, 2.5]}")).RootElement;
        Assert.Equal(JsonValueKind.Null, json.GetProperty("a").ValueKind);
        Assert.True(json.GetProperty("b").GetBoolean());
        Assert.False(json.GetProperty("c").GetBoolean());
        Assert.Equal("Nonesuch", json.GetProperty("d").GetString());
        Assert.Equal(2.5, json.GetProperty("e")[1].GetDouble());
    }

    [Fact]
    public void Empty_string_is_encoded_as_None()
    {
        Assert.Equal("{'command': 'x', 'data': None}", PyRepr.Encode(new PyDict().Add("command", "x").Add("data", "")));
    }

    [Fact]
    public void Stock_reply_is_a_list()
    {
        var reply = V0Replies.Stock(["Letter", "4x6"]);
        Assert.Equal("{'command': 'stock', 'data': ['Letter', '4x6']}", reply);
        var json = FdoParsers.DemoPage(reply);
        Assert.Equal(2, json.GetProperty("data").GetArrayLength());
    }

    [Fact]
    public void Scales_reply_empty_is_None_never_empty_dict()
    {
        var reply = V0Replies.Scales([]);
        Assert.Equal("{'command': 'scales', 'data': None}", reply);
        Assert.Equal("None", FdoParsers.ScaleJs(reply).GetProperty("data").GetString());
    }

    [Fact]
    public void Scales_reply_keeps_default_first_and_parses()
    {
        var reply = V0Replies.Scales([
            new ScaleListEntry("COM5", "Mettler Toledo PS60 (COM5)", true),
            new ScaleListEntry("COM7", "Dock 3 \"floor\" scale's", false),
        ]);
        Assert.Equal(
            "{'command': 'scales', 'data': {'COM5': {'port': 'COM5', 'description': 'Mettler Toledo PS60 (COM5)', 'type': 'serial', 'default': 'yes'}, " +
            "'COM7': {'port': 'COM7', 'description': 'Dock 3 floor scales', 'type': 'serial', 'default': 'no'}}}",
            reply);

        var first = FdoParsers.ScaleJs(reply).GetProperty("data").EnumerateObject().First().Value;
        Assert.Equal("COM5", first.GetProperty("port").GetString());
    }

    [Theory]
    [InlineData(null, "COM3", "Serial scale (COM3)")]
    [InlineData("  ", "COM3", "Serial scale (COM3)")]
    [InlineData("\\'\"", "HID-1", "USB scale")]
    public void Description_is_never_empty(string? description, string port, string expected) =>
        Assert.Equal(expected, V0Replies.SanitizeDescription(description, port));

    public static TheoryData<decimal, WeightUnit, int, ScaleStatus, bool, string, string, double> Readings => new()
    {
        // value, unit, decimals, status, stable, expected weight text, expected unit, pounds per scale.js
        { 12.40m, WeightUnit.Lb, 2, ScaleStatus.Stable, true, "12.40", "lb", 12.40 },
        { 1240.5m, WeightUnit.Lb, 1, ScaleStatus.Motion, false, "1240.5", "lb", 1240.5 },
        { 0m, WeightUnit.Lb, 2, ScaleStatus.Zero, true, "0.00", "lb", 0 },
        { -0.20m, WeightUnit.Lb, 2, ScaleStatus.UnderZero, false, "-0.20", "lb", -0.20 },
        { 2.5m, WeightUnit.Kg, 3, ScaleStatus.Stable, true, "2.500", "kg", 2.5 * 2.2046226 },
        { 80m, WeightUnit.Oz, 1, ScaleStatus.Stable, true, "80.0", "oz", 5.0 },
        { 1250m, WeightUnit.G, 0, ScaleStatus.Stable, true, "1.250", "kg", 1.25 * 2.2046226 },
        { 1.2m, WeightUnit.T, 1, ScaleStatus.Stable, true, "1200", "kg", 1200 * 2.2046226 },
    };

    [Theory]
    [MemberData(nameof(Readings))]
    public void Read_weight_reply_yields_the_pounds_scale_js_computes(
        decimal value, WeightUnit unit, int decimals, ScaleStatus status, bool stable, string weightText, string unitText, double pounds)
    {
        var reading = new ScaleReading(value, unit, status, stable, decimals, WeightKind.Gross, DateTimeOffset.UnixEpoch, null);
        var reply = V0Replies.ReadWeight(reading, "COM5");

        var data = FdoParsers.ScaleJs(reply).GetProperty("data");
        Assert.Equal(weightText, data.GetProperty("weight").GetString());
        Assert.Equal(unitText, data.GetProperty("unit").GetString());
        Assert.Equal(stable ? "true" : "false", data.GetProperty("stable").GetString());
        Assert.Equal(status.ToWire(), data.GetProperty("status").GetString());
        Assert.Equal("COM5", data.GetProperty("port").GetString());

        Assert.Equal(pounds, ScaleJsPounds(data), 6);
    }

    [Theory]
    [InlineData(ScaleStatus.OverWeight)]
    [InlineData(ScaleStatus.Fault)]
    [InlineData(ScaleStatus.RequiresCalibration)]
    [InlineData(ScaleStatus.RequiresRezero)]
    public void Faulted_reading_sends_weight_None_so_the_page_cannot_capture(ScaleStatus status)
    {
        var reading = new ScaleReading(999m, WeightUnit.Lb, status, false, 2, WeightKind.Gross, DateTimeOffset.UnixEpoch, null);
        var reply = V0Replies.ReadWeight(reading, "COM5");
        Assert.Contains("'weight': None", reply, StringComparison.Ordinal);

        var data = FdoParsers.ScaleJs(reply).GetProperty("data");
        Assert.True(double.IsNaN(ScaleJsPounds(data)));
    }

    [Fact]
    public void Read_weight_error_is_ignored_by_scale_js_but_parses()
    {
        var reply = V0Replies.ReadWeightError(ScaleErrorCodes.NotFound);
        Assert.Equal("{'command': 'read_weight', 'data': None, 'error': 'SCALE_NOT_FOUND'}", reply);
        var json = FdoParsers.ScaleJs(reply);
        Assert.Equal("None", json.GetProperty("data").GetString()); // truthy in JS, but data.weight is undefined → NaN
    }

    /// <summary>scale.js onMessage: parseFloat(weight); unit prefix kg ×2.2046226, oz ×0.0625, else lb.</summary>
    private static double ScaleJsPounds(JsonElement data)
    {
        var weightText = data.GetProperty("weight").GetString();
        if (!double.TryParse(weightText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value))
            return double.NaN;
        var unit = (data.GetProperty("unit").GetString() ?? "lb").ToLowerInvariant();
        return unit.StartsWith("kg", StringComparison.Ordinal) ? value * 2.2046226
            : unit.StartsWith("oz", StringComparison.Ordinal) ? value * 0.0625 : value;
    }
}
