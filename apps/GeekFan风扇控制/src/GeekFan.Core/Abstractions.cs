namespace GeekFan.Core;

public interface ISensorSource
{
    SensorReading Read();
}

public interface IFanBackend
{
    FanSpeeds ReadSpeeds();
    void SetTargets(int fan1Rpm, int fan2Rpm);
    void RestoreAutomatic();
}

public interface IModeSource
{
    LenovoMode ReadMode();
}

public interface IEnvironmentProbe
{
    EnvironmentState Read();
}

public interface IClock
{
    DateTimeOffset Now { get; }
}

/// <summary>Link to the out-of-process watchdog that restores firmware control if the loop stalls.</summary>
public interface IHeartbeat
{
    void Beat(bool customControlActive);

    /// <summary>True once after the watchdog has restored firmware control on its own.</summary>
    bool ConsumeTripped();
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.Now;
}

public sealed class NullHeartbeat : IHeartbeat
{
    public void Beat(bool customControlActive) { }
    public bool ConsumeTripped() => false;
}
