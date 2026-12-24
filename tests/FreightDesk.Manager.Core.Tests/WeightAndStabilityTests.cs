using FreightDesk.Manager.Core.Scales;
using Microsoft.Extensions.Time.Testing;

namespace FreightDesk.Manager.Core.Tests;

public class WeightMathTests
{
    [Fact]
    public void Conversions_use_exact_decimal_constants()
    {
        Assert.Equal(0.45359237m, WeightMath.ToKg(1m, WeightUnit.Lb));
        Assert.Equal(1m, WeightMath.ToLb(16m, WeightUnit.Oz));
        Assert.Equal(1m, WeightMath.Convert(453.59237m, WeightUnit.G, WeightUnit.Lb));
        Assert.Equal(2000m, WeightMath.Convert(2m, WeightUnit.T, WeightUnit.Kg));
    }

    [Theory]
    [InlineData(-0.001, 2, "0.00")]
    [InlineData(12.345, 2, "12.35")]
    [InlineData(1240, 0, "1240")]
    [InlineData(-5.5, 1, "-5.5")]
    public void Format_is_invariant_and_never_negative_zero(double value, int decimals, string expected) =>
        Assert.Equal(expected, WeightMath.Format((decimal)value, decimals));

    [Theory]
    [InlineData("lb", WeightUnit.Lb)]
    [InlineData("LBS", WeightUnit.Lb)]
    [InlineData("#", WeightUnit.Lb)]
    [InlineData("kg", WeightUnit.Kg)]
    [InlineData("g", WeightUnit.G)]
    [InlineData("oz", WeightUnit.Oz)]
    [InlineData("t", WeightUnit.T)]
    public void Parses_unit_tokens(string token, WeightUnit unit) => Assert.Equal(unit, WeightMath.ParseUnit(token));
}

public class StabilityFilterTests
{
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-10-16T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

    private StabilityFilter NewFilter() => new(new StabilityOptions(), _time);

    private static RawReading Sw(decimal value, int decimals = 2) =>
        new(value, WeightUnit.Lb, ScaleStatus.Unknown, HasDeviceStatus: false, Decimals: decimals);

    [Fact]
    public void Device_status_is_trusted()
    {
        var f = NewFilter();
        var r = f.Process(new RawReading(5m, WeightUnit.Lb, ScaleStatus.Motion, true, 2), WeightUnit.Lb);
        Assert.False(r.Stable);
        r = f.Process(new RawReading(5m, WeightUnit.Lb, ScaleStatus.Stable, true, 2), WeightUnit.Lb);
        Assert.True(r.Stable);
        Assert.Equal(ScaleStatus.Stable, r.Status);
    }

    [Fact]
    public void Software_stability_needs_min_samples_within_tolerance()
    {
        var f = NewFilter();
        ScaleReading r = null!;
        foreach (var v in new[] { 5.00m, 5.01m, 4.99m })
        {
            r = f.Process(Sw(v), WeightUnit.Lb);
            _time.Advance(TimeSpan.FromMilliseconds(100));
            Assert.False(r.Stable);
        }
        r = f.Process(Sw(5.00m), WeightUnit.Lb);
        Assert.True(r.Stable);
        Assert.Equal(ScaleStatus.Stable, r.Status);
    }

    [Fact]
    public void Drift_beyond_tolerance_is_motion()
    {
        var f = NewFilter();
        ScaleReading r = null!;
        foreach (var v in new[] { 5.00m, 5.10m, 5.20m, 5.30m, 5.40m })
        {
            r = f.Process(Sw(v), WeightUnit.Lb);
            _time.Advance(TimeSpan.FromMilliseconds(100));
        }
        Assert.False(r.Stable);
        Assert.Equal(ScaleStatus.Motion, r.Status);
    }

    [Fact]
    public void Old_samples_leave_the_window()
    {
        var f = NewFilter();
        for (var i = 0; i < 4; i++) f.Process(Sw(5m), WeightUnit.Lb);
        _time.Advance(TimeSpan.FromSeconds(2));
        var r = f.Process(Sw(5m), WeightUnit.Lb);
        Assert.False(r.Stable); // only one sample in the window now
    }

    [Fact]
    public void Ltl_division_sets_the_tolerance()
    {
        var f = NewFilter();
        ScaleReading r = null!;
        foreach (var v in new[] { 1240m, 1241m, 1240m, 1241m })
        {
            r = f.Process(new RawReading(v, WeightUnit.Lb, ScaleStatus.Unknown, false, 0, Resolution: 1m), WeightUnit.Lb);
            _time.Advance(TimeSpan.FromMilliseconds(100));
        }
        Assert.True(r.Stable);
    }

    [Fact]
    public void Zero_and_under_zero()
    {
        var f = NewFilter();
        var r = f.Process(new RawReading(0.004m, WeightUnit.Lb, ScaleStatus.Stable, true, 2), WeightUnit.Lb);
        Assert.Equal(ScaleStatus.Zero, r.Status);
        Assert.Equal(0m, r.Value);
        Assert.True(r.Stable);

        r = f.Process(new RawReading(-0.4m, WeightUnit.Lb, ScaleStatus.Stable, true, 2), WeightUnit.Lb);
        Assert.Equal(ScaleStatus.UnderZero, r.Status);
        Assert.False(r.Stable);
    }

    [Fact]
    public void Unit_change_resets_software_window()
    {
        var f = NewFilter();
        for (var i = 0; i < 4; i++) f.Process(Sw(5m), WeightUnit.Lb);
        var r = f.Process(new RawReading(2.27m, WeightUnit.Kg, ScaleStatus.Unknown, false, 2), WeightUnit.Lb);
        Assert.False(r.Stable);
    }

    [Fact]
    public void Missing_unit_uses_the_default()
    {
        var r = NewFilter().Process(new RawReading(3m, null, ScaleStatus.Stable, true, 1), WeightUnit.Kg);
        Assert.Equal(WeightUnit.Kg, r.Unit);
    }
}

public class SemVerTests
{
    [Theory]
    [InlineData("2.10.0", "2.9.1", 1)]
    [InlineData("2.0.0", "2.0.0", 0)]
    [InlineData("v1.2.3", "1.2.4", -1)]
    public void Compares(string a, string b, int sign)
    {
        Assert.True(SemVer.TryParse(a, out var va));
        Assert.True(SemVer.TryParse(b, out var vb));
        Assert.Equal(sign, Math.Sign(va.Value.CompareTo(vb.Value)));
    }

    [Theory]
    [InlineData("1.2")]
    [InlineData("1.2.3-beta")]
    [InlineData("01.2.3")]
    [InlineData("")]
    public void Rejects(string text) => Assert.False(SemVer.TryParse(text, out _));
}
