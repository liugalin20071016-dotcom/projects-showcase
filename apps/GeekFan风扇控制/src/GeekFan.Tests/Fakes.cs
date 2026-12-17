using GeekFan.Core;

namespace GeekFan.Tests;

internal sealed class FakeClock : IClock
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
    public void Advance(double seconds) => Now = Now.AddSeconds(seconds);
}

internal sealed class FakeSensors : ISensorSource
{
    public SensorReading Reading { get; set; } = new(60, 45, 40, 10);
    public bool Throw { get; set; }
    public SensorReading Read() => Throw ? throw new IOException("sensor") : Reading;
}

internal sealed class FakeFans : IFanBackend
{
    public FanSpeeds Speeds { get; set; } = new(2500, 2500);
    public List<int> Writes { get; } = [];
    public int Restores { get; private set; }
    public int FailWrites { get; set; }
    public bool FailReads { get; set; }

    public FanSpeeds ReadSpeeds() => FailReads ? throw new TimeoutException("ec") : Speeds;

    public void SetTargets(int fan1Rpm, int fan2Rpm)
    {
        if (FailWrites > 0)
        {
            FailWrites--;
            throw new TimeoutException("ec busy");
        }
        Writes.Add(fan1Rpm);
    }

    public void RestoreAutomatic() => Restores++;
}

internal sealed class FakeModes : IModeSource
{
    public LenovoMode Mode { get; set; } = LenovoMode.Geek;
    public LenovoMode ReadMode() => Mode;
}

internal sealed class FakeEnvironment : IEnvironmentProbe
{
    public DeviceSupport Support { get; set; } = DeviceSupport.Verified;
    public string? Conflict { get; set; }

    public EnvironmentState Read() => new(
        new DeviceInfo("LENOVO", "21N5", "ThinkBook 16p G5 IRX", "P5CN31WW", "LNVNB161216"),
        Support,
        Conflict,
        true);
}

internal sealed class FakeHeartbeat : IHeartbeat
{
    public bool Active { get; private set; }
    public bool Tripped { get; set; }
    public void Beat(bool customControlActive) => Active = customControlActive;

    public bool ConsumeTripped()
    {
        var tripped = Tripped;
        Tripped = false;
        return tripped;
    }
}

internal sealed class Rig
{
    public FakeClock Clock { get; } = new();
    public FakeSensors Sensors { get; } = new();
    public FakeFans Fans { get; } = new();
    public FakeModes Modes { get; } = new();
    public FakeEnvironment Environment { get; } = new();
    public FakeHeartbeat Heartbeat { get; } = new();
    public ControllerCore Core { get; }

    public Rig(GeekFanConfig? config = null) =>
        Core = new ControllerCore(config ?? new GeekFanConfig(), Sensors, Fans, Modes, Environment, Clock, Heartbeat);

    public ControllerStatus Run(double seconds)
    {
        ControllerStatus status = Core.Tick();
        for (var t = 0.5; t <= seconds; t += 0.5)
        {
            Clock.Advance(0.5);
            status = Core.Tick();
        }
        return status;
    }
}
