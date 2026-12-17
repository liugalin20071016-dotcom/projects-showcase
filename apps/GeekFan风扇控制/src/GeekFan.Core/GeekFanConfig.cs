using GeekFan.Core.Policy;

namespace GeekFan.Core;

/// <summary>Everything the service persists. Only the service writes it; the app edits through the pipe.</summary>
public sealed record GeekFanConfig
{
    public int Version { get; init; } = 1;

    /// <summary>Use the custom policy while Lenovo is in geek mode. Other modes always stay on firmware control.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Run the whole loop and read the EC, but never write fan targets. For first runs and diagnosis.</summary>
    public bool DryRun { get; init; }

    public int PollIntervalMs { get; init; } = 500;

    public IReadOnlyList<string> TrustedBiosVersions { get; init; } = ["P5CN31WW"];

    public bool TelemetryEnabled { get; init; } = true;

    public int TelemetryRetentionDays { get; init; } = 7;

    public PolicySettings Policy { get; init; } = new();

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (PollIntervalMs is < 250 or > 2000)
            errors.Add("采样间隔必须在 250–2000 ms 之间。");
        if (TelemetryRetentionDays is < 1 or > 90)
            errors.Add("日志保留天数必须在 1–90 天之间。");
        if (TrustedBiosVersions is null || TrustedBiosVersions.Any(string.IsNullOrWhiteSpace))
            errors.Add("BIOS 信任列表不能包含空值。");
        if (Policy is null)
            errors.Add("缺少风扇策略设置。");
        else
            errors.AddRange(Policy.Validate());
        return errors;
    }
}
