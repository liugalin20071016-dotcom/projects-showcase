using GeekFan.Core;
using LibreHardwareMonitor.Hardware;

namespace GeekFan.Hardware;

/// <summary>
/// CPU package temperature and power plus discrete GPU temperature and power via LibreHardwareMonitor.
/// The GPU is polled at most once per second to keep the overhead low.
/// </summary>
public sealed class LhmSensorSource : ISensorSource, IDisposable
{
    private static readonly TimeSpan GpuInterval = TimeSpan.FromSeconds(1);
    private readonly Computer _computer = new() { IsCpuEnabled = true, IsGpuEnabled = true };
    private ISensor? _cpuTemp;
    private ISensor? _cpuPower;
    private ISensor? _gpuTemp;
    private ISensor? _gpuPower;
    private IHardware? _cpu;
    private IHardware? _gpu;
    private DateTime _gpuUpdatedAt;
    private DateTime _discoveredAt;

    public LhmSensorSource() => _computer.Open();

    public SensorReading Read()
    {
        if (_cpu is null || (_cpuTemp is null && DateTime.UtcNow - _discoveredAt > TimeSpan.FromSeconds(10)))
            Discover();

        _cpu?.Update();
        if (_gpu is not null && DateTime.UtcNow - _gpuUpdatedAt >= GpuInterval)
        {
            _gpu.Update();
            _gpuUpdatedAt = DateTime.UtcNow;
        }

        return new SensorReading(
            Valid(_cpuTemp?.Value, -20, 125),
            Valid(_gpuTemp?.Value, -20, 125),
            Valid(_cpuPower?.Value, 0, 400),
            Valid(_gpuPower?.Value, 0, 400));
    }

    public void Dispose()
    {
        try
        {
            _computer.Close();
        }
        catch
        {
        }
    }

    private void Discover()
    {
        _discoveredAt = DateTime.UtcNow;
        _cpu = _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        _gpu = _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuNvidia)
               ?? _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuAmd);
        _cpu?.Update();
        _gpu?.Update();
        _gpuUpdatedAt = DateTime.UtcNow;
        _cpuTemp = Find(_cpu, SensorType.Temperature, "CPU Package", "Core Max", "Core (Tctl/Tdie)");
        _cpuPower = Find(_cpu, SensorType.Power, "CPU Package", "Package");
        _gpuTemp = Find(_gpu, SensorType.Temperature, "GPU Core", "GPU Hot Spot");
        _gpuPower = Find(_gpu, SensorType.Power, "GPU Package", "GPU Power", "GPU Core");
    }

    private static ISensor? Find(IHardware? hardware, SensorType type, params string[] names)
    {
        if (hardware is null)
            return null;
        var sensors = hardware.Sensors.Concat(hardware.SubHardware.SelectMany(s => s.Sensors))
            .Where(s => s.SensorType == type)
            .ToArray();
        foreach (var name in names)
        {
            var match = sensors.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match;
        }
        return null;
    }

    private static double? Valid(float? value, double min, double max) =>
        value is { } v && float.IsFinite(v) && v >= min && v <= max ? v : null;
}
