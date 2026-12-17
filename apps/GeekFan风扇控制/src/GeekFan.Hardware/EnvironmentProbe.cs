using System.Diagnostics;
using System.Runtime.InteropServices;
using GeekFan.Core;
using Microsoft.Win32;

namespace GeekFan.Hardware;

/// <summary>
/// Device identity, BIOS trust, AC state, and other fan tools that must not run at the same time.
/// The model and board are hard requirements: the EC protocol is specific to this machine.
/// </summary>
public sealed class EnvironmentProbe(Func<IReadOnlyList<string>> trustedBios) : IEnvironmentProbe
{
    private const string SupportedModel = "21N5";
    private const string SupportedBoard = "LNVNB161216";
    private static readonly string[] ConflictingExact =
        ["ThinkBookToolkit", "ThinkBookToolkit.Guardian", "ThinkBookToolkit.GpuWorker"];
    private const string ConflictingPrefix = "GeekFanController";

    public EnvironmentState Read()
    {
        var device = ReadDevice();
        var support =
            !device.Manufacturer.Equals("LENOVO", StringComparison.OrdinalIgnoreCase) ||
            !device.Model.Equals(SupportedModel, StringComparison.OrdinalIgnoreCase) ||
            !device.BoardProduct.Equals(SupportedBoard, StringComparison.OrdinalIgnoreCase)
                ? DeviceSupport.Unsupported
                : trustedBios().Contains(device.BiosVersion, StringComparer.OrdinalIgnoreCase)
                    ? DeviceSupport.Verified
                    : DeviceSupport.UnverifiedBios;
        return new EnvironmentState(device, support, FindConflict(), OnAcPower());
    }

    public static DeviceInfo ReadDevice()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS", writable: false);
        string Read(string name) => Convert.ToString(key?.GetValue(name))?.Trim() ?? string.Empty;
        return new DeviceInfo(
            Read("SystemManufacturer"),
            Read("SystemProductName"),
            Read("SystemFamily"),
            Read("BIOSVersion"),
            Read("BaseBoardProduct"));
    }

    private static string? FindConflict()
    {
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                var name = process.ProcessName;
                if (ConflictingExact.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                    name.StartsWith(ConflictingPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return name;
                }
            }
        }
        return null;
    }

    private static bool OnAcPower() =>
        !GetSystemPowerStatus(out var status) || status.ACLineStatus != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}
