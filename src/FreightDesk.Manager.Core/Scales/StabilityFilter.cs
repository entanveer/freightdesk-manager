namespace FreightDesk.Manager.Core.Scales;

public sealed class StabilityOptions
{
    public int WindowMs { get; set; } = 600;
    public int MinSamples { get; set; } = 4;
    public decimal ToleranceDivisions { get; set; } = 1m;
}

/// <summary>
/// Stable-weight detection (plan §5.4). Device-reported status wins. Otherwise a reading is
/// stable when at least <c>MinSamples</c> samples inside <c>WindowMs</c> all lie within
/// <c>ToleranceDivisions</c> × resolution of their median, with no unit change.
/// Not thread-safe: one instance per scale, fed from its reader loop.
/// </summary>
public sealed class StabilityFilter
{
    private readonly StabilityOptions _options;
    private readonly TimeProvider _time;
    private readonly Queue<(long Ticks, decimal Value)> _samples = new();
    private WeightUnit? _unit;

    public StabilityFilter(StabilityOptions options, TimeProvider time)
    {
        _options = options;
        _time = time;
    }

    public ScaleReading Process(RawReading raw, WeightUnit defaultUnit)
    {
        var now = _time.GetUtcNow();
        var unit = raw.Unit ?? defaultUnit;
        var resolution = raw.Resolution ?? (raw.Decimals > 0 ? Pow10(-raw.Decimals) : 1m);

        if (raw.Status.HidesWeight())
        {
            Reset();
            return new ScaleReading(raw.Value, unit, raw.Status, false, raw.Decimals, raw.Kind, now, raw.Resolution);
        }

        var value = raw.Value;
        var isZero = Math.Abs(value) < resolution / 2m;
        if (isZero) value = 0m;

        if (raw.HasDeviceStatus && raw.Status != ScaleStatus.Unknown)
        {
            var status = raw.Status;
            if (status == ScaleStatus.Stable && isZero) status = ScaleStatus.Zero;
            if (status == ScaleStatus.Stable && value < 0) status = ScaleStatus.UnderZero;
            var stable = status is ScaleStatus.Stable or ScaleStatus.Zero;
            return new ScaleReading(value, unit, status, stable, raw.Decimals, raw.Kind, now, raw.Resolution);
        }

        // Software stability.
        if (_unit != unit)
        {
            _samples.Clear();
            _unit = unit;
        }

        var nowTicks = now.UtcTicks;
        var windowTicks = TimeSpan.FromMilliseconds(_options.WindowMs).Ticks;
        while (_samples.Count > 0 && nowTicks - _samples.Peek().Ticks > windowTicks)
            _samples.Dequeue();
        _samples.Enqueue((nowTicks, value));

        var tolerance = Math.Max(resolution * _options.ToleranceDivisions, FallbackTolerance(unit));
        var swStable = false;
        if (_samples.Count >= _options.MinSamples)
        {
            var sorted = _samples.Select(s => s.Value).Order().ToArray();
            var median = sorted[sorted.Length / 2];
            swStable = sorted.All(v => Math.Abs(v - median) <= tolerance);
        }

        ScaleStatus swStatus;
        if (value < 0) swStatus = ScaleStatus.UnderZero;
        else if (!swStable) swStatus = ScaleStatus.Motion;
        else if (isZero) swStatus = ScaleStatus.Zero;
        else swStatus = ScaleStatus.Stable;

        return new ScaleReading(value, unit, swStatus, swStatus is ScaleStatus.Stable or ScaleStatus.Zero,
            raw.Decimals, raw.Kind, now, raw.Resolution);
    }

    public void Reset()
    {
        _samples.Clear();
        _unit = null;
    }

    /// <summary>Larger of 0.01 lb and 0.005 kg, expressed in <paramref name="unit"/>.</summary>
    private static decimal FallbackTolerance(WeightUnit unit) =>
        Math.Max(WeightMath.Convert(0.01m, WeightUnit.Lb, unit), WeightMath.Convert(0.005m, WeightUnit.Kg, unit));

    private static decimal Pow10(int exp)
    {
        var r = 1m;
        for (var i = 0; i < -exp; i++) r /= 10m;
        for (var i = 0; i < exp; i++) r *= 10m;
        return r;
    }
}
