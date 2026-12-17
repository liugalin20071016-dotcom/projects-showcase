using GeekFan.Core;
using GeekFan.Core.Policy;

namespace GeekFan.Tests;

public class FanPolicyTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UnixEpoch;
    private static readonly PolicySettings Defaults = new();

    private static SensorReading Idle(double cpu = 58, double watts = 45) => new(cpu, 45, watts - 10, 10);

    private static DateTimeOffset At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void Defaults_are_valid()
    {
        Assert.Empty(Defaults.Validate());
        Assert.Empty(new GeekFanConfig().Validate());
    }

    [Fact]
    public void Single_sample_temperature_spike_does_not_move_the_fan()
    {
        var policy = new FanPolicy(Defaults);
        var targets = new List<int>();
        for (var i = 0; i < 40; i++)
        {
            var cpu = i == 20 ? 68 : 58;
            targets.Add(policy.Evaluate(Idle(cpu), At(i * 0.5)).TargetRpm);
        }
        Assert.Single(targets.Distinct());
    }

    [Fact]
    public void Two_sample_spike_is_also_filtered()
    {
        var policy = new FanPolicy(Defaults);
        var targets = new List<int>();
        for (var i = 0; i < 40; i++)
        {
            var cpu = i is 20 or 21 ? 70 : 58;
            targets.Add(policy.Evaluate(Idle(cpu), At(i * 0.5)).TargetRpm);
        }
        Assert.Single(targets.Distinct());
    }

    [Fact]
    public void Sustained_heavy_load_reaches_high_speed_within_seconds()
    {
        var policy = new FanPolicy(Defaults);
        policy.Seed(2500, T0);
        double reached = -1;
        for (var i = 1; i <= 40; i++)
        {
            var t = i * 0.5;
            var result = policy.Evaluate(new SensorReading(85, 45, 146, 4), At(t));
            if (result.TargetRpm >= 5000 && reached < 0)
                reached = t;
        }
        Assert.InRange(reached, 0, 6);
    }

    [Fact]
    public void Short_power_burst_does_not_count_as_heavy_load()
    {
        var policy = new FanPolicy(Defaults);
        policy.Seed(3000, T0);
        var heavySeen = false;
        for (var i = 1; i <= 20; i++)
        {
            var watts = i is 10 or 11 ? 150 : 50;
            heavySeen |= policy.Evaluate(new SensorReading(60, 45, watts - 10, 10), At(i * 0.5)).HeavyLoad;
        }
        Assert.False(heavySeen);
    }

    [Fact]
    public void Temperature_driven_rise_uses_the_gentle_rate()
    {
        var policy = new FanPolicy(Defaults);
        policy.Seed(3000, T0);
        PolicyResult last = default;
        for (var i = 1; i <= 8; i++)
            last = policy.Evaluate(new SensorReading(80, 45, 60, 10), At(i * 0.5));
        // 4 s at 150 RPM/s from 3000 → about 3600, far below the 4900 the curve asks for.
        Assert.InRange(last.TargetRpm, 3400, 3800);
        Assert.False(last.HeavyLoad);
    }

    [Fact]
    public void Fan_holds_before_falling_then_falls_at_the_configured_rate()
    {
        var policy = new FanPolicy(Defaults);
        policy.Seed(5300, T0);
        for (var i = 1; i <= 10; i++)
            policy.Evaluate(new SensorReading(94, 50, 140, 5), At(i * 0.5));

        var held = policy.Evaluate(Idle(55, 40), At(5.5));
        var stillHeld = policy.Evaluate(Idle(55, 40), At(15));
        Assert.Equal(5300, held.TargetRpm);
        Assert.Equal(5300, stillHeld.TargetRpm);
        Assert.Equal(PolicyDriver.Hold, stillHeld.Driver);

        PolicyResult after = default;
        for (var t = 15.5; t <= 35; t += 0.5)
            after = policy.Evaluate(Idle(55, 40), At(t));
        // Hold ends at ~20 s (last demand at 5 s + 15 s); 15 s of falling at 60 RPM/s ≈ 900 RPM.
        Assert.InRange(after.TargetRpm, 4200, 4600);
    }

    [Fact]
    public void Small_demand_changes_inside_the_deadband_are_ignored()
    {
        var policy = new FanPolicy(Defaults);
        policy.Seed(3000, T0);
        PolicyResult last = default;
        for (var i = 1; i <= 20; i++)
            last = policy.Evaluate(new SensorReading(61, 40, 40, 5), At(i * 0.5)); // curve ≈ 3080
        Assert.Equal(3000, last.TargetRpm);
    }

    [Fact]
    public void Filtered_emergency_temperature_goes_straight_to_maximum()
    {
        var policy = new FanPolicy(Defaults);
        policy.Seed(2500, T0);
        PolicyResult last = default;
        for (var i = 1; i <= 4; i++)
            last = policy.Evaluate(new SensorReading(96, 50, 60, 5), At(i * 0.5));
        Assert.True(last.Emergency);
        Assert.Equal(Defaults.MaxRpm, last.TargetRpm);
    }

    [Fact]
    public void Extreme_raw_sample_triggers_emergency_without_waiting()
    {
        var policy = new FanPolicy(Defaults);
        policy.Seed(2500, T0);
        policy.Evaluate(Idle(), At(0.5));
        var result = policy.Evaluate(new SensorReading(99, 50, 60, 5), At(1));
        Assert.True(result.Emergency);
        Assert.Equal(Defaults.MaxRpm, result.TargetRpm);
    }

    [Fact]
    public void Gpu_curve_alone_can_drive_the_fan()
    {
        var policy = new FanPolicy(Defaults with { NormalRiseRpmPerSecond = 2000 });
        policy.Seed(2000, T0);
        PolicyResult last = default;
        for (var i = 1; i <= 10; i++)
            last = policy.Evaluate(new SensorReading(50, 75, 40, 60), At(i * 0.5));
        Assert.Equal(4800, last.TargetRpm);
    }

    [Fact]
    public void Missing_cpu_power_disables_feed_forward_but_not_temperature_control()
    {
        var policy = new FanPolicy(Defaults);
        var result = policy.Evaluate(new SensorReading(70, null, null, null), T0);
        Assert.Null(result.SustainedPowerW);
        Assert.Equal(3900, result.TargetRpm);
    }

    [Fact]
    public void Updating_settings_keeps_the_current_output()
    {
        var policy = new FanPolicy(Defaults);
        policy.Seed(4000, T0);
        policy.Evaluate(new SensorReading(75, 50, 60, 5), At(0.5));
        policy.UpdateSettings(Defaults with { MaxRpm = 5000 });
        var result = policy.Evaluate(new SensorReading(75, 50, 60, 5), At(1));
        Assert.InRange(result.TargetRpm, 4000, 5000);
    }

    [Theory]
    [InlineData(55, 2500)]
    [InlineData(59, 2900)]
    [InlineData(90, 5300)]
    [InlineData(20, 1500)]
    public void Curve_interpolates_linearly(double temp, int rpm) =>
        Assert.Equal(rpm, Curve.Evaluate(Defaults.CpuCurve, temp));

    [Fact]
    public void Validation_rejects_a_falling_curve_and_bad_ranges()
    {
        var bad = Defaults with
        {
            CpuCurve = [new(40, 3000), new(50, 2000)],
            MaxRpm = 7000,
            FallRpmPerSecond = 0
        };
        var errors = bad.Validate();
        Assert.Contains(errors, e => e.Contains("不能下降"));
        Assert.Contains(errors, e => e.Contains("最高转速"));
        Assert.Contains(errors, e => e.Contains("降速速率"));
    }
}
