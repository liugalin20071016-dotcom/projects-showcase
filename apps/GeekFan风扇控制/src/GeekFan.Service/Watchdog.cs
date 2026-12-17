using System.Diagnostics;
using GeekFan.Hardware;

namespace GeekFan.Service;

/// <summary>Keeps one watchdog child process alive next to the service.</summary>
internal sealed class WatchdogLauncher(FileLog log)
{
    private Process? _process;
    private int _starts;

    public void EnsureRunning()
    {
        if (_process is { HasExited: false })
            return;
        var executable = Environment.ProcessPath;
        if (executable is null)
            return;
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("--watchdog");
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        try
        {
            _process?.Dispose();
            _process = Process.Start(start);
            if (_starts++ > 0)
                log.Write("看门狗进程已重新启动。");
        }
        catch (Exception ex)
        {
            log.Write("无法启动看门狗：" + ex.Message);
        }
    }
}

/// <summary>
/// Separate process that returns the fans to firmware control if the service dies or its loop
/// stops beating for 5 s while custom control is active. Deliberately independent of the config file.
/// </summary>
internal static class WatchdogMode
{
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(5);

    public static int Run(string[] args)
    {
        if (args.Length < 2 || !int.TryParse(args[1], out var parentId))
            return 2;
        var log = new FileLog("watchdog.log");
        var heartbeat = OpenHeartbeat();
        if (heartbeat is null)
        {
            log.Write("看门狗无法打开心跳共享内存，退出。");
            return 3;
        }

        Process? parent = null;
        try
        {
            parent = Process.GetProcessById(parentId);
        }
        catch (ArgumentException)
        {
        }

        var fans = new EcFanBackend();
        using (heartbeat)
        {
            while (true)
            {
                var exited = parent is null || parent.WaitForExit(1000);
                if (exited)
                {
                    if (heartbeat.Active)
                        Restore(fans, log, "服务进程意外退出");
                    return 0;
                }
                if (heartbeat.Active && DateTime.UtcNow - heartbeat.LastBeatUtc > StallLimit && Restore(fans, log, "控制循环停滞超过 5 秒"))
                    heartbeat.MarkTripped();
            }
        }
    }

    private static SharedHeartbeat? OpenHeartbeat()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                return SharedHeartbeat.Open();
            }
            catch
            {
                Thread.Sleep(500);
            }
        }
        return null;
    }

    private static bool Restore(EcFanBackend fans, FileLog log, string reason)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                fans.RestoreAutomatic();
                log.Write($"看门狗：{reason}，已交还固件控制。");
                return true;
            }
            catch (Exception ex) when (attempt == 3)
            {
                log.Write($"看门狗：{reason}，交还固件控制失败：{ex.Message}");
            }
            catch
            {
            }
            Thread.Sleep(300);
        }
        return false;
    }
}
