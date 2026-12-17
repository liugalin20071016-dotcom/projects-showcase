using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GeekFan.Core;
using Microsoft.Win32;

namespace GeekFan.Hardware;

/// <summary>Reads the Lenovo performance mode published by the LenovoProcessManagement service.</summary>
public sealed class LenovoModeSource : IModeSource
{
    internal const string PowerSliderKey =
        @"SYSTEM\CurrentControlSet\Services\LenovoProcessManagement\Performance\PowerSlider";

    public LenovoMode ReadMode()
    {
        using var key = Registry.LocalMachine.OpenSubKey(PowerSliderKey, writable: false);
        if (key is null)
            return LenovoMode.Unknown;
        var capability = ReadInt(key, "ITS_FN_Capability", 0);
        var name = (capability & 0x10) != 0 ? "ITS_CurrentSettingV" : "ITS_CurrentSetting";
        return ReadInt(key, name, -1) switch
        {
            0 => LenovoMode.Intelligent,
            1 => LenovoMode.PowerSaving,
            3 => LenovoMode.Performance,
            4 => LenovoMode.Geek,
            _ => LenovoMode.Unknown
        };
    }

    internal static int ReadInt(RegistryKey key, string name, int fallback)
    {
        try
        {
            return Convert.ToInt32(key.GetValue(name, fallback));
        }
        catch
        {
            return fallback;
        }
    }
}

/// <summary>
/// Switches between performance and geek mode through the LenovoProcessManagement service's
/// user-defined control codes (165 / 172) and confirms the change by reading the mode back.
/// </summary>
public sealed class LenovoModeSwitcher(IModeSource modes)
{
    private const string ServiceName = "LenovoProcessManagement";
    private const int MinimumDispatcherVersion = 8192;
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceUserDefinedControl = 0x0100;
    private const uint ServiceRunning = 0x00000004;

    public static int CommandFor(LenovoMode mode) => mode switch
    {
        LenovoMode.Performance => 165,
        LenovoMode.Geek => 172,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "只支持在性能模式和极客模式之间切换。")
    };

    public void SwitchTo(LenovoMode target, bool onAcPower)
    {
        var command = CommandFor(target);
        if (target == LenovoMode.Geek && !onAcPower)
            throw new InvalidOperationException("使用电池时无法进入极客模式，请先接上电源。");
        if (ReadDispatcherVersion() < MinimumDispatcherVersion)
            throw new NotSupportedException("没有检测到联想模式服务的现代接口。");

        var manager = OpenSCManager(null, null, ScManagerConnect);
        if (manager == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法连接 Windows 服务管理器。");
        try
        {
            var service = OpenService(manager, ServiceName, ServiceQueryStatus | ServiceUserDefinedControl);
            if (service == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法打开联想模式服务。");
            try
            {
                if (!QueryServiceStatus(service, out var status) || status.CurrentState != ServiceRunning)
                    throw new InvalidOperationException("联想模式服务没有运行。");
                if (!ControlService(service, (uint)command, out _))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "联想模式服务拒绝了切换命令。");
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(manager);
        }

        var stopwatch = Stopwatch.StartNew();
        LenovoMode observed;
        do
        {
            Thread.Sleep(100);
            observed = modes.ReadMode();
            if (observed == target)
                return;
        }
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(3));
        throw new InvalidOperationException($"命令已发送，但模式仍为 {observed}。");
    }

    private static int ReadDispatcherVersion()
    {
        using var key = Registry.LocalMachine.OpenSubKey(LenovoModeSource.PowerSliderKey, writable: false);
        return key is null ? -1 : LenovoModeSource.ReadInt(key, "Version", -1);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr manager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(IntPtr service, out ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(IntPtr service, uint control, out ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
