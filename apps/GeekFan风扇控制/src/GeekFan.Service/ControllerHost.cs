using GeekFan.Core;
using GeekFan.Core.Policy;
using GeekFan.Hardware;
using Microsoft.Extensions.Hosting;

namespace GeekFan.Service;

internal sealed record ServiceOptions(bool ForceDryRun);

/// <summary>Owns the hardware, runs the control loop and serialises every command against it.</summary>
internal sealed class ControllerHost : BackgroundService
{
    private readonly object _sync = new();
    private readonly FileLog _log;
    private readonly ConfigStore _store;
    private readonly ServiceOptions _options;
    private readonly Telemetry _telemetry = new();
    private readonly ISensorSource _sensors;
    private readonly EcFanBackend _fans = new();
    private readonly LenovoModeSource _modes = new();
    private readonly LenovoModeSwitcher _switcher;
    private readonly SharedHeartbeat? _heartbeat;
    private readonly WatchdogLauncher? _watchdog;
    private readonly ControllerCore _core;
    private GeekFanConfig _persisted;
    private ControllerStatus? _status;
    private bool _shutDown;

    public ControllerHost(FileLog log, ConfigStore store, ServiceOptions options)
    {
        _log = log;
        _store = store;
        _options = options;
        _persisted = store.Load();
        _switcher = new LenovoModeSwitcher(_modes);
        _sensors = new ResilientSensorSource(() => new LhmSensorSource(), log.Write);
        try
        {
            _heartbeat = SharedHeartbeat.Create();
            _watchdog = new WatchdogLauncher(log);
        }
        catch (Exception ex)
        {
            log.Write("看门狗共享内存不可用，将在没有看门狗的情况下运行：" + ex.Message);
        }
        var environment = new EnvironmentProbe(() => _persisted.TrustedBiosVersions);
        _core = new ControllerCore(Effective(_persisted), _sensors, _fans, _modes, environment, new SystemClock(), _heartbeat);
        _core.Log += log.Write;
    }

    public event Action<ControllerStatus>? StatusChanged;

    public ControllerStatus? Status
    {
        get { lock (_sync) return _status; }
    }

    public IReadOnlyList<HistoryPoint> History
    {
        get { lock (_sync) return _core.History; }
    }

    public GeekFanConfig Config
    {
        get { lock (_sync) return _core.Config; }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.Write($"GeekFan 服务启动{(_options.ForceDryRun ? "（演练模式：不写入风扇）" : string.Empty)}。");
        while (!stoppingToken.IsCancellationRequested)
        {
            var started = Environment.TickCount64;
            ControllerStatus status;
            GeekFanConfig config;
            lock (_sync)
            {
                if (_shutDown)
                    return;
                status = _core.Tick();
                config = _core.Config;
                _status = status;
            }
            _watchdog?.EnsureRunning();
            _telemetry.Record(status, config);
            try
            {
                StatusChanged?.Invoke(status);
            }
            catch
            {
            }
            var elapsed = (int)(Environment.TickCount64 - started);
            try
            {
                await Task.Delay(Math.Max(50, config.PollIntervalMs - elapsed), stoppingToken);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        Shutdown("服务停止");
    }

    public void Shutdown(string reason)
    {
        lock (_sync)
        {
            if (_shutDown)
                return;
            _shutDown = true;
            _core.Shutdown();
            _log.Write($"{reason}，已交还固件控制。");
        }
        (_sensors as IDisposable)?.Dispose();
    }

    public void Suspend()
    {
        lock (_sync)
            _core.Suspend();
        _log.Write("系统即将睡眠，已交还固件控制。");
    }

    public void Resume()
    {
        lock (_sync)
            _core.Resume();
        _log.Write("系统已唤醒。");
    }

    public GeekFanConfig SaveConfig(GeekFanConfig incoming)
    {
        lock (_sync)
        {
            // The trust list only changes through TrustBios, which probes the EC first.
            var merged = _persisted with
            {
                Enabled = incoming.Enabled,
                DryRun = incoming.DryRun,
                PollIntervalMs = incoming.PollIntervalMs,
                TelemetryEnabled = incoming.TelemetryEnabled,
                TelemetryRetentionDays = incoming.TelemetryRetentionDays,
                Policy = incoming.Policy ?? new PolicySettings()
            };
            return Persist(merged, "设置已保存。");
        }
    }

    public GeekFanConfig SetEnabled(bool enabled)
    {
        lock (_sync)
            return Persist(_persisted with { Enabled = enabled }, enabled ? "已启用自定义曲线。" : "已停用自定义曲线。");
    }

    public GeekFanConfig ResetPolicy()
    {
        lock (_sync)
            return Persist(_persisted with { Policy = new PolicySettings() }, "风扇策略已恢复默认。");
    }

    public void SwitchMode(LenovoMode target)
    {
        var onAc = Status?.OnAcPower ?? true;
        _switcher.SwitchTo(target, onAc);
        _log.Write($"已切换到 {target} 模式。");
    }

    /// <summary>Trust the current BIOS after a read-only EC probe returns plausible fan speeds.</summary>
    public GeekFanConfig TrustBios()
    {
        lock (_sync)
        {
            var device = EnvironmentProbe.ReadDevice();
            if (_status?.Support != DeviceSupport.UnverifiedBios)
                throw new InvalidOperationException("当前设备不需要或不允许信任 BIOS。");
            if (_status.ConflictingProcess is { } conflict)
                throw new InvalidOperationException($"请先退出 {conflict}。");
            for (var i = 0; i < 2; i++)
            {
                var speeds = _fans.ReadSpeeds();
                if (speeds.Fan1Rpm is < 0 or > 9000 || speeds.Fan2Rpm is < 0 or > 9000)
                    throw new InvalidOperationException($"EC 返回的转速不合理（{speeds.Fan1Rpm}/{speeds.Fan2Rpm}），不信任此 BIOS。");
                Thread.Sleep(300);
            }
            var trusted = _persisted.TrustedBiosVersions.Append(device.BiosVersion).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return Persist(_persisted with { TrustedBiosVersions = trusted }, $"已信任 BIOS {device.BiosVersion}。");
        }
    }

    private GeekFanConfig Persist(GeekFanConfig config, string message)
    {
        var errors = config.Validate();
        if (errors.Count > 0)
            throw new InvalidDataException(string.Join(" ", errors));
        _store.Save(config);
        _persisted = config;
        _core.ApplyConfig(Effective(config));
        _log.Write(message);
        return _core.Config;
    }

    private GeekFanConfig Effective(GeekFanConfig config) =>
        _options.ForceDryRun ? config with { DryRun = true } : config;
}
