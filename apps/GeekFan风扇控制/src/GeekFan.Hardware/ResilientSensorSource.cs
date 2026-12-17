using GeekFan.Core;

namespace GeekFan.Hardware;

/// <summary>
/// Creates the real sensor source lazily and keeps retrying every 30 s if that fails,
/// so a transient driver or dependency problem does not need a service restart.
/// </summary>
public sealed class ResilientSensorSource(Func<ISensorSource> factory, Action<string> log) : ISensorSource, IDisposable
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);
    private ISensorSource? _inner;
    private DateTime _nextAttempt;
    private string? _lastError;

    public SensorReading Read()
    {
        if (_inner is null)
        {
            if (DateTime.UtcNow < _nextAttempt)
                throw new InvalidOperationException(_lastError ?? "传感器尚未就绪。");
            try
            {
                _inner = factory();
                if (_lastError is not null)
                    log("传感器已恢复。");
                _lastError = null;
            }
            catch (Exception ex)
            {
                _nextAttempt = DateTime.UtcNow + RetryInterval;
                var message = "传感器初始化失败：" + ex.GetBaseException().Message;
                if (message != _lastError)
                    log(message + "（30 秒后重试）");
                _lastError = message;
                throw new InvalidOperationException(message, ex);
            }
        }
        return _inner.Read();
    }

    public void Dispose() => (_inner as IDisposable)?.Dispose();
}
