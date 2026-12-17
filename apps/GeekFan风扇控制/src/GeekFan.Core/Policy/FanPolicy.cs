namespace GeekFan.Core.Policy;

/// <summary>Which input currently decides the fan target.</summary>
public enum PolicyDriver
{
    Floor,
    Temperature,
    Power,
    Hold,
    Emergency
}

public readonly record struct PolicyResult(
    int TargetRpm,
    PolicyDriver Driver,
    double? FilteredCpuC,
    double? FilteredGpuC,
    double? SustainedPowerW,
    bool HeavyLoad,
    bool Emergency);

/// <summary>
/// Fan policy: filter the inputs instead of throttling the output.
/// Temperature spikes are removed with a short median; power only counts when it is sustained;
/// a confirmed heavy load may rise fast, everything else rises gently; the fan holds before it falls.
/// </summary>
public sealed class FanPolicy
{
    private readonly Queue<(DateTimeOffset Time, double Value)> _cpuTemps = new();
    private readonly Queue<(DateTimeOffset Time, double Value)> _gpuTemps = new();
    private readonly Queue<(DateTimeOffset Time, double Value)> _powers = new();
    private double? _heldCpu;
    private double? _heldGpu;
    private double? _output;
    private DateTimeOffset _lastUpdate;
    private DateTimeOffset _lastDemandAtOrAbove;

    public FanPolicy(PolicySettings settings) => Settings = settings;

    public PolicySettings Settings { get; private set; }

    /// <summary>Swap settings without losing the filter state or the current output.</summary>
    public void UpdateSettings(PolicySettings settings)
    {
        Settings = settings;
        if (_output is { } output)
            _output = Math.Clamp(output, settings.MinRpm, settings.MaxRpm);
    }

    /// <summary>Start from the measured speed so taking over does not cause a jump.</summary>
    public void Seed(int currentRpm, DateTimeOffset now)
    {
        _output = Math.Clamp(currentRpm, Settings.MinRpm, Settings.MaxRpm);
        _lastUpdate = now;
        _lastDemandAtOrAbove = now;
    }

    public void Reset()
    {
        _cpuTemps.Clear();
        _gpuTemps.Clear();
        _powers.Clear();
        _heldCpu = null;
        _heldGpu = null;
        _output = null;
    }

    public PolicyResult Evaluate(SensorReading reading, DateTimeOffset now)
    {
        var s = Settings;
        var filteredCpu = Push(_cpuTemps, reading.CpuTempC, now, s.SpikeFilterSeconds, Median);
        var filteredGpu = Push(_gpuTemps, reading.GpuTempC, now, s.SpikeFilterSeconds, Median);
        double? power = reading.CpuPowerW is { } cpuW ? cpuW + (reading.GpuPowerW ?? 0) : null;
        var sustainedPower = Push(_powers, power, now, s.SustainSeconds, Minimum);

        _heldCpu = Hysteresis(_heldCpu, filteredCpu, s.HysteresisC);
        _heldGpu = Hysteresis(_heldGpu, filteredGpu, s.HysteresisC);

        var temperatureDemand = Math.Max(
            Curve.Evaluate(s.CpuCurve, _heldCpu) ?? 0,
            Curve.Evaluate(s.GpuCurve, _heldGpu) ?? 0);
        var powerDemand = sustainedPower is { } w && s.PowerCurve.Count > 0 && w >= s.PowerCurve[0].X
            ? Curve.Evaluate(s.PowerCurve, w) ?? 0
            : 0;
        var demand = Math.Clamp(Math.Max(temperatureDemand, powerDemand), s.MinRpm, s.MaxRpm);

        var emergency =
            filteredCpu >= s.CpuEmergencyC || filteredGpu >= s.GpuEmergencyC ||
            reading.CpuTempC >= s.CpuEmergencyC + s.EmergencyRawMarginC ||
            reading.GpuTempC >= s.GpuEmergencyC + s.EmergencyRawMarginC;
        var heavy = sustainedPower >= s.HeavyLoadWatts;

        var driver = demand <= s.MinRpm
            ? PolicyDriver.Floor
            : powerDemand > temperatureDemand ? PolicyDriver.Power : PolicyDriver.Temperature;

        if (emergency)
        {
            _output = s.MaxRpm;
            _lastDemandAtOrAbove = now;
            driver = PolicyDriver.Emergency;
        }
        else if (_output is not { } output)
        {
            _output = demand;
            _lastDemandAtOrAbove = now;
        }
        else
        {
            var seconds = Math.Max(0, (now - _lastUpdate).TotalSeconds);
            if (demand >= output)
            {
                _lastDemandAtOrAbove = now;
                if (demand - output >= s.DeadbandRpm || demand >= s.MaxRpm)
                {
                    var rate = heavy ? s.FastRiseRpmPerSecond : s.NormalRiseRpmPerSecond;
                    _output = Math.Min(demand, output + rate * seconds);
                }
            }
            else if ((now - _lastDemandAtOrAbove).TotalSeconds < s.HoldSeconds)
            {
                driver = PolicyDriver.Hold;
            }
            else if (output - demand >= s.DeadbandRpm / 2.0)
            {
                _output = Math.Max(demand, output - s.FallRpmPerSecond * seconds);
            }
        }

        _lastUpdate = now;
        return new PolicyResult(
            Snap(_output!.Value),
            driver,
            filteredCpu,
            filteredGpu,
            sustainedPower,
            heavy,
            emergency);
    }

    private static double? Push(
        Queue<(DateTimeOffset Time, double Value)> window,
        double? value,
        DateTimeOffset now,
        double seconds,
        Func<IEnumerable<double>, double> reduce)
    {
        if (value is { } v && double.IsFinite(v))
            window.Enqueue((now, v));
        while (window.Count > 0 && (now - window.Peek().Time).TotalSeconds > seconds)
            window.Dequeue();
        return window.Count == 0 ? null : reduce(window.Select(sample => sample.Value));
    }

    private static double Median(IEnumerable<double> values)
    {
        // Lower median: with an even count, prefer the cooler sample so a lone spike never wins.
        var sorted = values.Order().ToArray();
        return sorted[(sorted.Length - 1) / 2];
    }

    private static double Minimum(IEnumerable<double> values) => values.Min();

    private static double? Hysteresis(double? held, double? current, double band)
    {
        if (current is not { } value)
            return null;
        return held is not { } h || value >= h || h - value >= band ? value : h;
    }

    private static int Snap(double rpm) => (int)Math.Round(rpm / 100.0) * 100;
}

public static class Curve
{
    public static int? Evaluate(IReadOnlyList<CurvePoint> curve, double? x)
    {
        if (x is not { } value || curve.Count == 0)
            return null;
        if (value <= curve[0].X)
            return curve[0].Rpm;
        if (value >= curve[^1].X)
            return curve[^1].Rpm;
        for (var i = 0; i < curve.Count - 1; i++)
        {
            var (a, b) = (curve[i], curve[i + 1]);
            if (value >= a.X && value <= b.X)
                return (int)Math.Round(a.Rpm + (b.Rpm - a.Rpm) * (value - a.X) / (b.X - a.X));
        }
        return curve[^1].Rpm;
    }
}
