namespace GeekFan.Core;

public enum LenovoMode
{
    Unknown,
    Intelligent,
    PowerSaving,
    Performance,
    Geek
}

/// <summary>One sample of the inputs the fan policy cares about. Null means "not available".</summary>
public readonly record struct SensorReading(
    double? CpuTempC,
    double? GpuTempC,
    double? CpuPowerW,
    double? GpuPowerW)
{
    public bool HasAnyTemperature => CpuTempC is not null || GpuTempC is not null;
}

public readonly record struct FanSpeeds(int Fan1Rpm, int Fan2Rpm)
{
    public int Max => Math.Max(Fan1Rpm, Fan2Rpm);
}

public sealed record DeviceInfo(
    string Manufacturer,
    string Model,
    string Family,
    string BiosVersion,
    string BoardProduct);

public enum DeviceSupport
{
    Verified,
    UnverifiedBios,
    Unsupported
}

/// <summary>Slow-changing facts about the machine, refreshed every few seconds.</summary>
public sealed record EnvironmentState(
    DeviceInfo Device,
    DeviceSupport Support,
    string? ConflictingProcess,
    bool OnAcPower);
