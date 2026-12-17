using GeekFan.Core.Policy;

namespace GeekFan.Core;

public enum ControlState
{
    /// <summary>Lenovo firmware drives the fans.</summary>
    Firmware,

    /// <summary>This service drives the fans.</summary>
    Custom
}

/// <summary>Why custom control is not active. <see cref="None"/> means it is (or is about to be).</summary>
public enum Blocker
{
    None,
    Disabled,
    NotGeekMode,
    ModeUnknown,
    SensorsUnavailable,
    ConflictingProcess,
    UnverifiedBios,
    UnsupportedDevice,
    FaultBackoff,
    Suspended,
    Starting
}

public sealed record ControllerStatus
{
    public DateTimeOffset Time { get; init; }
    public LenovoMode Mode { get; init; }
    public ControlState State { get; init; }
    public Blocker Blocker { get; init; }
    public bool Enabled { get; init; }
    public bool DryRun { get; init; }

    public double? CpuTempC { get; init; }
    public double? GpuTempC { get; init; }
    public double? CpuPowerW { get; init; }
    public double? GpuPowerW { get; init; }
    public double? FilteredCpuC { get; init; }
    public double? SustainedPowerW { get; init; }

    /// <summary>What the policy asks for (also computed while firmware is in control, as a preview).</summary>
    public int TargetRpm { get; init; }
    public PolicyDriver Driver { get; init; }
    public bool HeavyLoad { get; init; }
    public int? Fan1Rpm { get; init; }
    public int? Fan2Rpm { get; init; }

    public bool OnAcPower { get; init; }
    public DeviceInfo? Device { get; init; }
    public DeviceSupport Support { get; init; }
    public string? ConflictingProcess { get; init; }

    public int FaultCount { get; init; }
    public string? LastError { get; init; }
    public DateTimeOffset? LastErrorAt { get; init; }
}

/// <summary>Compact one-per-second record for the live charts.</summary>
public readonly record struct HistoryPoint(
    long T,
    double? Cpu,
    double? Gpu,
    double? CpuW,
    double? GpuW,
    int Target,
    int? Fan,
    bool Custom);
