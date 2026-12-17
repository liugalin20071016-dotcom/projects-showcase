namespace GeekFan.Core.Policy;

/// <summary>A point on a curve: an input value (°C or W) mapped to a fan speed.</summary>
public sealed record CurvePoint(double X, int Rpm);

/// <summary>
/// Tunables for <see cref="FanPolicy"/>. Defaults come from the 2026-10-10 measurements:
/// temperature curves are the user's tuned curves; the power feed-forward starts above the
/// daily-use band (44–62 W) and reaches full speed well below the 146 W stress plateau.
/// </summary>
public sealed record PolicySettings
{
    public int MinRpm { get; init; } = 1500;
    public int MaxRpm { get; init; } = 5300;

    public IReadOnlyList<CurvePoint> CpuCurve { get; init; } =
    [
        new(30, 1500), new(35, 1600), new(40, 1700), new(45, 1800), new(50, 2100),
        new(55, 2500), new(60, 3000), new(65, 3400), new(70, 3900), new(75, 4500),
        new(80, 4900), new(85, 5200), new(90, 5300)
    ];

    public IReadOnlyList<CurvePoint> GpuCurve { get; init; } =
    [
        new(30, 1500), new(35, 1600), new(40, 1700), new(45, 1800), new(50, 2100),
        new(55, 2500), new(60, 3000), new(65, 3500), new(70, 4200), new(75, 4800),
        new(80, 5200), new(85, 5300)
    ];

    /// <summary>Sustained CPU+GPU power → fan speed. Below the first point it contributes nothing.</summary>
    public IReadOnlyList<CurvePoint> PowerCurve { get; init; } =
    [
        new(90, 2200), new(100, 4300), new(120, 5000), new(135, 5300)
    ];

    /// <summary>Temperatures are the median over this window, which removes sub-second spikes.</summary>
    public double SpikeFilterSeconds { get; init; } = 2.5;

    /// <summary>Power only counts if it stayed above a level for this long (minimum over the window).</summary>
    public double SustainSeconds { get; init; } = 2.0;

    /// <summary>A falling temperature must drop this far before the curve follows it down.</summary>
    public double HysteresisC { get; init; } = 3;

    /// <summary>Sustained power at or above this is a confirmed heavy load and unlocks the fast rise.</summary>
    public double HeavyLoadWatts { get; init; } = 95;

    public double FastRiseRpmPerSecond { get; init; } = 800;
    public double NormalRiseRpmPerSecond { get; init; } = 150;

    /// <summary>After the demand drops, keep the current speed this long before slowing down.</summary>
    public double HoldSeconds { get; init; } = 15;

    public double FallRpmPerSecond { get; init; } = 60;

    /// <summary>Ignore changes smaller than this so the fan does not hunt by a few hundred RPM.</summary>
    public int DeadbandRpm { get; init; } = 200;

    public double CpuEmergencyC { get; init; } = 95;
    public double GpuEmergencyC { get; init; } = 87;

    /// <summary>A single raw sample this far above the emergency limit triggers it without waiting for the filter.</summary>
    public double EmergencyRawMarginC { get; init; } = 3;

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        void Check(bool ok, string message)
        {
            if (!ok)
                errors.Add(message);
        }

        Check(MinRpm is >= 1000 and <= 4000 && MinRpm % 100 == 0, "最低转速必须在 1000–4000 RPM 之间，且为 100 的整数倍。");
        Check(MaxRpm is >= 3000 and <= 6000 && MaxRpm % 100 == 0, "最高转速必须在 3000–6000 RPM 之间，且为 100 的整数倍。");
        Check(MinRpm < MaxRpm, "最低转速必须小于最高转速。");
        CheckCurve(CpuCurve, "CPU 曲线", 20, 110, 2, errors);
        CheckCurve(GpuCurve, "GPU 曲线", 20, 110, 2, errors);
        CheckCurve(PowerCurve, "功耗曲线", 10, 300, 0, errors);
        Check(InRange(SpikeFilterSeconds, 0.5, 10), "尖峰过滤窗口必须在 0.5–10 秒之间。");
        Check(InRange(SustainSeconds, 0.5, 10), "持续功耗判定窗口必须在 0.5–10 秒之间。");
        Check(InRange(HysteresisC, 0, 10), "降温回差必须在 0–10°C 之间。");
        Check(InRange(HeavyLoadWatts, 30, 300), "重负载功耗阈值必须在 30–300 W 之间。");
        Check(InRange(FastRiseRpmPerSecond, 100, 3000), "快速升速必须在 100–3000 RPM/s 之间。");
        Check(InRange(NormalRiseRpmPerSecond, 20, 2000), "普通升速必须在 20–2000 RPM/s 之间。");
        Check(InRange(HoldSeconds, 0, 120), "降速前保持时间必须在 0–120 秒之间。");
        Check(InRange(FallRpmPerSecond, 5, 1000), "降速速率必须在 5–1000 RPM/s 之间。");
        Check(DeadbandRpm is >= 0 and <= 1000, "死区必须在 0–1000 RPM 之间。");
        Check(InRange(CpuEmergencyC, 80, 105), "CPU 紧急温度必须在 80–105°C 之间。");
        Check(InRange(GpuEmergencyC, 70, 100), "GPU 紧急温度必须在 70–100°C 之间。");
        Check(InRange(EmergencyRawMarginC, 0, 10), "紧急温度瞬时裕量必须在 0–10°C 之间。");
        return errors;

        void CheckCurve(IReadOnlyList<CurvePoint>? curve, string name, double minX, double maxX, int minPoints, List<string> sink)
        {
            if (curve is null || curve.Count < minPoints || curve.Count > 20)
            {
                sink.Add($"{name}的点数必须在 {minPoints}–20 之间。");
                return;
            }
            for (var i = 0; i < curve.Count; i++)
            {
                var point = curve[i];
                if (point is null || !InRange(point.X, minX, maxX))
                    sink.Add($"{name}第 {i + 1} 个点超出 {minX}–{maxX} 的范围。");
                else if (point.Rpm < MinRpm || point.Rpm > MaxRpm || point.Rpm % 100 != 0)
                    sink.Add($"{name}第 {i + 1} 个点的转速必须在最低和最高转速之间，且为 100 的整数倍。");
                if (i > 0 && point is not null && curve[i - 1] is { } previous)
                {
                    if (point.X <= previous.X)
                        sink.Add($"{name}的横坐标必须严格递增。");
                    if (point.Rpm < previous.Rpm)
                        sink.Add($"{name}的转速不能下降。");
                }
            }
        }
    }

    private static bool InRange(double value, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max;
}
