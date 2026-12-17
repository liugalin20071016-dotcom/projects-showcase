using GeekFan.Core;

namespace GeekFan.Tests;

public class ControllerCoreTests
{
    [Fact]
    public void First_tick_restores_firmware_control_then_takes_over_in_geek_mode()
    {
        var rig = new Rig();
        var status = rig.Run(1);
        Assert.Equal(1, rig.Fans.Restores);
        Assert.Equal(ControlState.Custom, status.State);
        Assert.NotEmpty(rig.Fans.Writes);
        Assert.True(rig.Heartbeat.Active);
    }

    [Fact]
    public void Takeover_starts_from_the_measured_speed()
    {
        var rig = new Rig();
        rig.Fans.Speeds = new FanSpeeds(3300, 3200);
        rig.Sensors.Reading = new SensorReading(75, 45, 60, 10);
        rig.Run(0);
        Assert.Equal(3300, rig.Fans.Writes[0]);
    }

    [Fact]
    public void Leaving_geek_mode_hands_control_back()
    {
        var rig = new Rig();
        rig.Run(1);
        var restoresBefore = rig.Fans.Restores;
        rig.Modes.Mode = LenovoMode.Performance;
        var status = rig.Run(1);
        Assert.Equal(ControlState.Firmware, status.State);
        Assert.Equal(Blocker.NotGeekMode, status.Blocker);
        Assert.Equal(restoresBefore + 1, rig.Fans.Restores);
        Assert.False(rig.Heartbeat.Active);
    }

    [Fact]
    public void Conflicting_tool_blocks_takeover_and_avoids_the_ec()
    {
        var rig = new Rig();
        rig.Environment.Conflict = "ThinkBookToolkit";
        var status = rig.Run(2);
        Assert.Equal(Blocker.ConflictingProcess, status.Blocker);
        Assert.Empty(rig.Fans.Writes);
        Assert.Equal(0, rig.Fans.Restores);
        Assert.Null(status.Fan1Rpm);
    }

    [Fact]
    public void Unverified_bios_stays_on_firmware()
    {
        var rig = new Rig();
        rig.Environment.Support = DeviceSupport.UnverifiedBios;
        var status = rig.Run(2);
        Assert.Equal(Blocker.UnverifiedBios, status.Blocker);
        Assert.Empty(rig.Fans.Writes);
    }

    [Fact]
    public void A_single_ec_error_is_retried_without_giving_up()
    {
        var rig = new Rig();
        rig.Run(1);
        rig.Fans.FailWrites = 1;
        rig.Sensors.Reading = new SensorReading(85, 45, 146, 4);
        var status = rig.Run(3);
        Assert.Equal(ControlState.Custom, status.State);
        Assert.Equal(1, status.FaultCount);
    }

    [Fact]
    public void Three_ec_errors_in_a_row_back_off_then_rearm_automatically()
    {
        var rig = new Rig();
        rig.Run(1);
        rig.Fans.FailWrites = 3;
        rig.Sensors.Reading = new SensorReading(85, 45, 146, 4);
        var status = rig.Run(3);
        Assert.Equal(ControlState.Firmware, status.State);
        Assert.Equal(Blocker.FaultBackoff, status.Blocker);

        status = rig.Run(31);
        Assert.Equal(ControlState.Custom, status.State);
    }

    [Fact]
    public void Dry_run_never_writes_fan_targets()
    {
        var rig = new Rig(new GeekFanConfig { DryRun = true });
        rig.Sensors.Reading = new SensorReading(85, 45, 146, 4);
        var status = rig.Run(5);
        Assert.Equal(ControlState.Custom, status.State);
        Assert.True(status.DryRun);
        Assert.Empty(rig.Fans.Writes);
        Assert.Equal(0, rig.Fans.Restores);
        Assert.True(status.TargetRpm >= 5000);
    }

    [Fact]
    public void Disabling_hands_control_back_and_reenabling_takes_over_again()
    {
        var rig = new Rig();
        rig.Run(1);
        rig.Core.ApplyConfig(rig.Core.Config with { Enabled = false });
        var status = rig.Run(1);
        Assert.Equal(Blocker.Disabled, status.Blocker);
        rig.Core.ApplyConfig(rig.Core.Config with { Enabled = true });
        status = rig.Run(1);
        Assert.Equal(ControlState.Custom, status.State);
    }

    [Fact]
    public void Lost_sensors_hand_control_back_after_the_grace_period()
    {
        var rig = new Rig();
        rig.Run(1);
        rig.Sensors.Throw = true;
        var status = rig.Run(1);
        Assert.Equal(ControlState.Custom, status.State);
        status = rig.Run(2.5);
        Assert.Equal(Blocker.SensorsUnavailable, status.Blocker);
    }

    [Fact]
    public void A_persistent_sensor_failure_is_reported_once_with_its_cause()
    {
        var rig = new Rig();
        rig.Sensors.Throw = true;
        var status = rig.Run(5);
        Assert.Equal(Blocker.SensorsUnavailable, status.Blocker);
        Assert.Equal(1, status.FaultCount);
        Assert.Contains("sensor", status.LastError);
    }

    [Fact]
    public void Watchdog_trip_is_reported_and_control_is_resumed()
    {
        var rig = new Rig();
        rig.Run(1);
        rig.Heartbeat.Tripped = true;
        var status = rig.Run(1);
        Assert.Equal(ControlState.Custom, status.State);
        Assert.Equal(1, status.FaultCount);
        Assert.Contains("看门狗", status.LastError);
    }

    [Fact]
    public void Suspend_restores_and_resume_rearms()
    {
        var rig = new Rig();
        rig.Run(1);
        rig.Core.Suspend();
        var status = rig.Run(1);
        Assert.Equal(Blocker.Suspended, status.Blocker);
        rig.Core.Resume();
        status = rig.Run(1);
        Assert.Equal(ControlState.Custom, status.State);
    }

    [Fact]
    public void Failed_restore_keeps_the_watchdog_armed_and_retries()
    {
        var rig = new Rig();
        rig.Run(1);
        var restoring = new ThrowingRestoreFans(rig.Fans);
        var core = new ControllerCore(new GeekFanConfig(), rig.Sensors, restoring, rig.Modes, rig.Environment, rig.Clock, rig.Heartbeat);
        restoring.FailRestores = 100;
        core.Tick();
        Assert.True(rig.Heartbeat.Active);
        restoring.FailRestores = 0;
        rig.Clock.Advance(0.5);
        core.Tick();
        Assert.Equal(ControlState.Custom, core.State);
    }

    [Fact]
    public void Shutdown_restores_firmware_control()
    {
        var rig = new Rig();
        rig.Run(1);
        var before = rig.Fans.Restores;
        rig.Core.Shutdown();
        Assert.Equal(before + 1, rig.Fans.Restores);
        Assert.False(rig.Heartbeat.Active);
    }

    [Fact]
    public void History_is_recorded_once_per_second()
    {
        var rig = new Rig();
        rig.Run(10);
        Assert.InRange(rig.Core.History.Count, 10, 11);
    }

    private sealed class ThrowingRestoreFans(FakeFans inner) : IFanBackend
    {
        public int FailRestores { get; set; }
        public FanSpeeds ReadSpeeds() => inner.ReadSpeeds();
        public void SetTargets(int fan1Rpm, int fan2Rpm) => inner.SetTargets(fan1Rpm, fan2Rpm);

        public void RestoreAutomatic()
        {
            if (FailRestores-- > 0)
                throw new TimeoutException("restore");
            inner.RestoreAutomatic();
        }
    }
}
