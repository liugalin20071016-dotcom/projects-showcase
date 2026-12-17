using GeekFan.Core.Policy;

namespace GeekFan.Core;

/// <summary>
/// The control loop as a deterministic state machine. Not thread-safe: the host serialises calls.
/// Rules: custom control only in geek mode, on a verified device, with sensors, without a conflicting
/// tool; any doubt returns control to the firmware. Transient EC errors are retried; three in a row
/// back off for 30 s and then re-arm automatically.
/// </summary>
public sealed class ControllerCore
{
    private static readonly TimeSpan EnvironmentInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RefreshWriteInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SensorGrace = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FaultBackoff = TimeSpan.FromSeconds(30);
    private const int FailuresBeforeBackoff = 3;
    private const int HistoryCapacity = 600;

    private readonly ISensorSource _sensors;
    private readonly IFanBackend _fans;
    private readonly IModeSource _modes;
    private readonly IEnvironmentProbe _environment;
    private readonly IClock _clock;
    private readonly IHeartbeat _heartbeat;
    private readonly FanPolicy _policy;
    private readonly Queue<HistoryPoint> _history = new();

    private ControlState _state = ControlState.Firmware;
    private bool _restorePending;
    private bool _firstTick = true;
    private bool _suspended;
    private EnvironmentState? _env;
    private DateTimeOffset _envAt;
    private FanSpeeds? _speeds;
    private DateTimeOffset _speedsAt;
    private int? _lastWritten;
    private DateTimeOffset _lastWriteAt;
    private int _consecutiveFailures;
    private DateTimeOffset? _backoffUntil;
    private DateTimeOffset? _lastValidSensorAt;
    private string? _lastSensorError;
    private DateTimeOffset _lastHistoryAt;
    private int _faultCount;
    private string? _lastError;
    private DateTimeOffset? _lastErrorAt;

    public ControllerCore(
        GeekFanConfig config,
        ISensorSource sensors,
        IFanBackend fans,
        IModeSource modes,
        IEnvironmentProbe environment,
        IClock clock,
        IHeartbeat? heartbeat = null)
    {
        Config = config;
        _sensors = sensors;
        _fans = fans;
        _modes = modes;
        _environment = environment;
        _clock = clock;
        _heartbeat = heartbeat ?? new NullHeartbeat();
        _policy = new FanPolicy(config.Policy);
    }

    public event Action<string>? Log;

    public GeekFanConfig Config { get; private set; }

    public ControlState State => _state;

    public IReadOnlyList<HistoryPoint> History => _history.ToArray();

    public ControllerStatus Tick()
    {
        var now = _clock.Now;
        var env = RefreshEnvironment(now);
        var mayTouchEc = env.Support == DeviceSupport.Verified && env.ConflictingProcess is null;

        if (_firstTick)
        {
            _firstTick = false;
            // Clean slate after a crash or an unclean stop: firmware control is always a safe start.
            if (mayTouchEc && !Config.DryRun)
                _restorePending = true;
        }

        if (_heartbeat.ConsumeTripped() && _state == ControlState.Custom)
        {
            RecordError("控制循环曾停滞，看门狗已交还固件控制；已重新接管。");
            _state = ControlState.Firmware;
            _lastWritten = null;
        }

        if (_restorePending && mayTouchEc)
            TryRestore();

        var mode = SafeReadMode();
        var reading = SafeReadSensors(now);
        var blocker = Decide(env, mode, now);

        if (blocker != Blocker.None && _state == ControlState.Custom)
            LeaveCustom(blocker);
        else if (blocker == Blocker.None && _state == ControlState.Firmware && !_restorePending)
            EnterCustom(now);

        var result = _policy.Evaluate(reading, now);
        if (_state == ControlState.Custom)
            Apply(result.TargetRpm, now);

        RefreshSpeeds(now, mayTouchEc);
        _heartbeat.Beat(_state == ControlState.Custom || _restorePending);
        RecordHistory(now, reading, result);

        return new ControllerStatus
        {
            Time = now,
            Mode = mode,
            State = _state,
            Blocker = _state == ControlState.Custom ? Blocker.None : Decide(env, mode, now),
            Enabled = Config.Enabled,
            DryRun = Config.DryRun,
            CpuTempC = reading.CpuTempC,
            GpuTempC = reading.GpuTempC,
            CpuPowerW = reading.CpuPowerW,
            GpuPowerW = reading.GpuPowerW,
            FilteredCpuC = result.FilteredCpuC,
            SustainedPowerW = result.SustainedPowerW,
            TargetRpm = result.TargetRpm,
            Driver = result.Driver,
            HeavyLoad = result.HeavyLoad,
            Fan1Rpm = _speeds?.Fan1Rpm,
            Fan2Rpm = _speeds?.Fan2Rpm,
            OnAcPower = env.OnAcPower,
            Device = env.Device,
            Support = env.Support,
            ConflictingProcess = env.ConflictingProcess,
            FaultCount = _faultCount,
            LastError = _lastError,
            LastErrorAt = _lastErrorAt
        };
    }

    /// <summary>Hot-swap settings. Only a change of dry-run hands control back first.</summary>
    public void ApplyConfig(GeekFanConfig config)
    {
        var dryRunChanged = config.DryRun != Config.DryRun;
        if (dryRunChanged && _state == ControlState.Custom)
            LeaveCustom(Blocker.Disabled);
        Config = config;
        _policy.UpdateSettings(config.Policy);
        _backoffUntil = null;
        _consecutiveFailures = 0;
    }

    public void Suspend()
    {
        _suspended = true;
        if (_state == ControlState.Custom)
            LeaveCustom(Blocker.Suspended);
    }

    public void Resume()
    {
        _suspended = false;
        _policy.Reset();
        _envAt = default;
    }

    /// <summary>Called on service stop and system shutdown.</summary>
    public void Shutdown()
    {
        if (_state == ControlState.Custom)
            LeaveCustom(Blocker.Disabled);
        else if (_restorePending)
            TryRestore();
        _heartbeat.Beat(_restorePending);
    }

    private Blocker Decide(EnvironmentState env, LenovoMode mode, DateTimeOffset now)
    {
        if (_suspended)
            return Blocker.Suspended;
        if (!Config.Enabled)
            return Blocker.Disabled;
        if (env.Support == DeviceSupport.Unsupported)
            return Blocker.UnsupportedDevice;
        if (env.Support == DeviceSupport.UnverifiedBios)
            return Blocker.UnverifiedBios;
        if (env.ConflictingProcess is not null)
            return Blocker.ConflictingProcess;
        if (mode == LenovoMode.Unknown)
            return Blocker.ModeUnknown;
        if (mode != LenovoMode.Geek)
            return Blocker.NotGeekMode;
        if (_lastValidSensorAt is not { } seen || now - seen > SensorGrace)
            return Blocker.SensorsUnavailable;
        if (_backoffUntil is { } until && now < until)
            return Blocker.FaultBackoff;
        return Blocker.None;
    }

    private void EnterCustom(DateTimeOffset now)
    {
        int seed;
        try
        {
            var speeds = _fans.ReadSpeeds();
            _speeds = speeds;
            _speedsAt = now;
            seed = speeds.Max;
        }
        catch (Exception ex)
        {
            Fail("读取风扇转速失败：" + ex.Message, now);
            return;
        }

        _policy.Seed(seed, now);
        _state = ControlState.Custom;
        _lastWritten = null;
        _consecutiveFailures = 0;
        Log?.Invoke($"接管风扇控制，起始转速 {seed} RPM{(Config.DryRun ? "（演练模式，不写入）" : string.Empty)}。");
    }

    private void LeaveCustom(Blocker reason)
    {
        _state = ControlState.Firmware;
        _lastWritten = null;
        if (!Config.DryRun)
            _restorePending = true;
        TryRestore();
        Log?.Invoke($"交还固件控制：{reason}。");
    }

    private void Apply(int target, DateTimeOffset now)
    {
        if (_lastWritten == target && now - _lastWriteAt < RefreshWriteInterval)
            return;
        if (Config.DryRun)
        {
            _lastWritten = target;
            _lastWriteAt = now;
            return;
        }

        try
        {
            _fans.SetTargets(target, target);
            _lastWritten = target;
            _lastWriteAt = now;
            _consecutiveFailures = 0;
        }
        catch (Exception ex)
        {
            Fail("写入风扇转速失败：" + ex.Message, now);
        }
    }

    private void Fail(string message, DateTimeOffset now)
    {
        RecordError(message);
        _consecutiveFailures++;
        if (_consecutiveFailures < FailuresBeforeBackoff)
            return;
        _consecutiveFailures = 0;
        _backoffUntil = now + FaultBackoff;
        if (_state == ControlState.Custom)
            LeaveCustom(Blocker.FaultBackoff);
    }

    private void TryRestore()
    {
        if (!_restorePending)
            return;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                _fans.RestoreAutomatic();
                _restorePending = false;
                return;
            }
            catch (Exception ex) when (attempt == 3)
            {
                RecordError("交还固件控制失败，将在下一轮重试：" + ex.Message);
            }
            catch
            {
            }
        }
    }

    private EnvironmentState RefreshEnvironment(DateTimeOffset now)
    {
        if (_env is not null && now - _envAt < EnvironmentInterval)
            return _env;
        try
        {
            _env = _environment.Read();
        }
        catch (Exception ex)
        {
            RecordError("读取设备状态失败：" + ex.Message);
            _env ??= new EnvironmentState(
                new DeviceInfo("", "", "", "", ""),
                DeviceSupport.Unsupported,
                null,
                true);
        }
        _envAt = now;
        return _env;
    }

    private LenovoMode SafeReadMode()
    {
        try
        {
            return _modes.ReadMode();
        }
        catch
        {
            return LenovoMode.Unknown;
        }
    }

    private SensorReading SafeReadSensors(DateTimeOffset now)
    {
        SensorReading reading;
        try
        {
            reading = _sensors.Read();
            _lastSensorError = null;
        }
        catch (Exception ex)
        {
            reading = default;
            // Report each distinct sensor problem once so the UI can explain "sensors unavailable".
            if (ex.Message != _lastSensorError)
            {
                _lastSensorError = ex.Message;
                RecordError(ex.Message.StartsWith("传感器", StringComparison.Ordinal) ? ex.Message : "读取传感器失败：" + ex.Message);
            }
        }
        if (reading.HasAnyTemperature)
            _lastValidSensorAt = now;
        return reading;
    }

    private void RefreshSpeeds(DateTimeOffset now, bool mayTouchEc)
    {
        var interval = _state == ControlState.Custom ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(2);
        if (!mayTouchEc || now - _speedsAt < interval)
            return;
        _speedsAt = now;
        try
        {
            _speeds = _fans.ReadSpeeds();
        }
        catch
        {
            _speeds = null;
        }
    }

    private void RecordHistory(DateTimeOffset now, SensorReading reading, PolicyResult result)
    {
        if (now - _lastHistoryAt < TimeSpan.FromSeconds(1))
            return;
        _lastHistoryAt = now;
        _history.Enqueue(new HistoryPoint(
            now.ToUnixTimeMilliseconds(),
            reading.CpuTempC,
            reading.GpuTempC,
            reading.CpuPowerW,
            reading.GpuPowerW,
            result.TargetRpm,
            _speeds?.Max,
            _state == ControlState.Custom));
        while (_history.Count > HistoryCapacity)
            _history.Dequeue();
    }

    private void RecordError(string message)
    {
        _faultCount++;
        _lastError = message;
        _lastErrorAt = _clock.Now;
        Log?.Invoke(message);
    }
}
