using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using GeekFan.Core.Gpu;
using Microsoft.Win32;

namespace GeekFan.App;

/// <summary>Windows' own per-app GPU choice, the same list Settings → Display → Graphics edits.</summary>
internal sealed class RegistryGpuPreferenceStore : IGpuPreferenceStore
{
    private const string KeyPath = @"Software\Microsoft\DirectX\UserGpuPreferences";

    public string? Get(string exePath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue(exePath) as string;
    }

    public void Set(string exePath, string? data)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        if (data is null)
            key.DeleteValue(exePath, throwOnMissingValue: false);
        else
            key.SetValue(exePath, data, RegistryValueKind.String);
    }
}

/// <summary>
/// "独显独占": while it is on, programs can be dragged between the discrete and the integrated GPU.
/// Everything is temporary: turning it off, or restarting the PC, puts every program back.
///
/// A move writes the program's Windows GPU preference (exe path, or app ID for Store apps), then
/// restarts only the "--type=gpu-process" child of Chromium/Electron programs so they switch without
/// closing. Other programs switch the next time they are opened.
/// </summary>
internal sealed class GpuSwitch
{
    private const string RunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string RunOnceName = "GeekFanGpuReset";

    /// <summary>Below this a program is treated as not drawing anything right now.</summary>
    private const double IdleMB = 4;

    private readonly GpuExclusive _core;
    private readonly object _lock = new();
    private readonly Dictionary<string, DateTime> _movedAt = new(StringComparer.OrdinalIgnoreCase);

    public GpuSwitch()
    {
        var statePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GeekFan", "gpu-exclusive.json");
        _core = new GpuExclusive(new RegistryGpuPreferenceStore(), new JsonGpuExclusiveStateStore(statePath));
        _core.ResetIfRebooted(BootId());
        UpdateRunOnce();
    }

    public bool Enabled => _core.State.Enabled;

    /// <summary>Run once at the next sign-in (RunOnce) and at every GeekFan start: undoes changes from an earlier boot.</summary>
    public static void ResetAfterRestart() => _ = new GpuSwitch();

    public SwitchResult SetEnabled(bool enabled)
    {
        lock (_lock)
        {
            if (enabled)
            {
                _core.SetEnabled(true, BootId());
                UpdateRunOnce();
                return new SwitchResult([], [], []);
            }
            var names = _core.RestoreAll();
            UpdateRunOnce();
            return Restart(names);
        }
    }

    /// <summary>Moves every running copy of a program to the integrated (true) or discrete (false) GPU.</summary>
    public SwitchResult Move(string processName, bool toIntegrated)
    {
        if (string.IsNullOrWhiteSpace(processName) || ProcessKiller.IsProtected(processName))
            throw new InvalidOperationException($"{processName} 是系统或 GeekFan 自身需要的进程，不能切换显卡。");
        lock (_lock)
        {
            if (!_core.State.Enabled)
                throw new InvalidOperationException("先打开独显独占，才能切换程序的显卡。");
            var keys = Running(processName).Select(p => p.Key).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (keys.Count == 0)
                throw new InvalidOperationException($"{processName} 没有在运行。");
            var boot = BootId();
            foreach (var key in keys)
                _core.Apply(key, processName, toIntegrated ? GpuExclusive.Integrated : GpuExclusive.Discrete, boot);
            UpdateRunOnce();
            return Restart([processName]);
        }
    }

    public sealed record SwitchResult(IReadOnlyList<string> Moved, IReadOnlyList<string> NeedReopen, IReadOnlyList<string> TooSoon);

    private SwitchResult Restart(IEnumerable<string> names)
    {
        var moved = new List<string>();
        var reopen = new List<string>();
        var tooSoon = new List<string>();
        foreach (var name in names)
        {
            switch (GpuProcess.Restart(name))
            {
                case GpuProcess.RestartResult.Restarted:
                    moved.Add(name);
                    _movedAt[name] = DateTime.UtcNow;
                    break;
                case GpuProcess.RestartResult.TooSoon:
                    tooSoon.Add(name);
                    break;
                case GpuProcess.RestartResult.NotChromium:
                    if (Running(name).Count > 0)
                        reopen.Add(name);
                    break;
            }
        }
        return new SwitchResult(moved, reopen, tooSoon);
    }

    /// <summary>
    /// One row per program, placed in the column of the GPU that actually holds its memory, with what
    /// GeekFan set for it ("target") so the page can say when a switch is still waiting for a reopen.
    /// </summary>
    public JsonObject Snapshot(JsonArray adapters)
    {
        lock (_lock)
        {
            var merged = new Dictionary<string, (int Count, double Discrete, double Integrated, double Util, bool Protected)>(StringComparer.OrdinalIgnoreCase);
            foreach (var adapter in adapters)
            {
                var kind = adapter!["kind"]!.GetValue<string>();
                if (kind is not ("discrete" or "integrated"))
                    continue;
                foreach (var p in adapter["processes"]!.AsArray())
                {
                    var name = p!["name"]!.GetValue<string>();
                    var mb = p["dedicatedMB"]!.GetValue<double>() + p["sharedMB"]!.GetValue<double>();
                    var m = merged.GetValueOrDefault(name);
                    merged[name] = (
                        Math.Max(m.Count, p["count"]!.GetValue<int>()),
                        m.Discrete + (kind == "discrete" ? mb : 0),
                        m.Integrated + (kind == "integrated" ? mb : 0),
                        Math.Max(m.Util, p["util"]!.GetValue<double>()),
                        p["protected"]!.GetValue<bool>());
                }
            }

            var now = DateTime.UtcNow;
            var programs = new JsonArray();
            foreach (var (name, m) in merged.OrderByDescending(kv => kv.Value.Discrete + kv.Value.Integrated))
            {
                if (m.Discrete < IdleMB && m.Integrated < IdleMB)
                    continue;
                var target = _core.TargetOf(name);
                programs.Add(new JsonObject
                {
                    ["name"] = name,
                    ["count"] = m.Count,
                    ["discreteMB"] = Math.Round(m.Discrete),
                    ["integratedMB"] = Math.Round(m.Integrated),
                    ["util"] = Math.Round(m.Util, 1),
                    ["gpu"] = m.Integrated >= m.Discrete ? "integrated" : "discrete",
                    ["target"] = target switch { GpuExclusive.Integrated => "integrated", GpuExclusive.Discrete => "discrete", _ => null },
                    ["protected"] = m.Protected,
                    ["chromium"] = !m.Protected && GpuProcess.IsChromium(name),
                    ["switching"] = _movedAt.TryGetValue(name, out var at) && now - at < TimeSpan.FromSeconds(10)
                });
            }
            return new JsonObject
            {
                ["exclusive"] = _core.State.Enabled,
                ["programs"] = programs
            };
        }
    }

    /// <summary>A sign-in after a restart undoes everything even if GeekFan does not start with Windows.</summary>
    private void UpdateRunOnce()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunOnceKey);
        if (_core.State.Enabled || _core.State.Entries.Count > 0)
            key.SetValue(RunOnceName, $"\"{Environment.ProcessPath}\" --gpu-reset");
        else
            key.DeleteValue(RunOnceName, throwOnMissingValue: false);
    }

    /// <summary>When Windows last started, to the minute; a different value means the PC restarted.</summary>
    private string BootId()
    {
        var boot = DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
        // The clock and tick count drift a little between calls: keep the stored id if it is within a few minutes.
        if (DateTime.TryParse(_core.State.BootId, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var stored)
            && Math.Abs((stored - boot).TotalMinutes) < 3)
            return _core.State.BootId!;
        return boot.ToString("yyyy-MM-ddTHH:mm:00Z", CultureInfo.InvariantCulture);
    }

    private sealed record RunningApp(int Pid, string Key);

    private static List<RunningApp> Running(string processName)
    {
        var list = new List<RunningApp>();
        foreach (var p in Process.GetProcessesByName(processName))
        {
            using (p)
            {
                try
                {
                    var key = AppUserModelId(p.Id) ?? p.MainModule?.FileName;
                    if (key is not null)
                        list.Add(new RunningApp(p.Id, key));
                }
                catch
                {
                    // Elevated or exiting processes cannot be inspected; they are simply not listed.
                }
            }
        }
        return list;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, char[]? id);

    /// <summary>The Store app ID of a packaged process ("Package_family!App"); null for ordinary programs.</summary>
    private static string? AppUserModelId(int pid)
    {
        using var handle = NativeProcess.OpenLimited(pid);
        if (handle is null)
            return null;
        var buffer = new char[130]; // APPLICATION_USER_MODEL_ID_MAX_LENGTH
        var length = (uint)buffer.Length;
        return GetApplicationUserModelId(handle.Handle, ref length, buffer) == 0 && length > 1
            ? new string(buffer, 0, (int)length - 1)
            : null;
    }
}

/// <summary>
/// Chromium and Electron programs draw through one "--type=gpu-process" child. Ending only that child makes
/// the program start a new one, which picks its GPU again under the current Windows setting; windows, tabs
/// and sign-ins stay. Chromium gives up on the GPU after several crashes in a row, so each program is
/// restarted at most twice in two minutes.
/// </summary>
internal static class GpuProcess
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(2);
    private const int MaxInWindow = 2;
    private static readonly Dictionary<string, bool> ChromiumCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, List<DateTime>> Restarts = new(StringComparer.OrdinalIgnoreCase);

    public enum RestartResult { Restarted, TooSoon, NotChromium }

    public static bool IsChromium(string processName)
    {
        lock (ChromiumCache)
        {
            if (ChromiumCache.TryGetValue(processName, out var known))
                return known;
        }
        var result = FindGpuProcesses(processName).Count > 0;
        // Only remember a "yes": a program may not have started its GPU process yet.
        if (result)
        {
            lock (ChromiumCache)
                ChromiumCache[processName] = true;
        }
        return result;
    }

    public static RestartResult Restart(string processName)
    {
        var gpu = FindGpuProcesses(processName);
        if (gpu.Count == 0)
            return RestartResult.NotChromium;
        lock (Restarts)
        {
            var now = DateTime.UtcNow;
            var recent = Restarts.TryGetValue(processName, out var list) ? list.Where(t => now - t < Window).ToList() : [];
            if (recent.Count >= MaxInWindow)
                return RestartResult.TooSoon;
            recent.Add(now);
            Restarts[processName] = recent;
        }
        foreach (var pid in gpu)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill();
            }
            catch
            {
                // Already gone, or not ours to end.
            }
        }
        return RestartResult.Restarted;
    }

    private static List<int> FindGpuProcesses(string processName)
    {
        var session = Process.GetCurrentProcess().SessionId;
        var list = new List<int>();
        foreach (var p in Process.GetProcessesByName(processName))
        {
            using (p)
            {
                if (p.SessionId == session && NativeProcess.CommandLine(p.Id) is { } line && line.Contains("--type=gpu-process", StringComparison.Ordinal))
                    list.Add(p.Id);
            }
        }
        return list;
    }
}

internal sealed class NativeProcess : IDisposable
{
    private const uint QueryLimitedInformation = 0x1000;
    private const int ProcessCommandLineInformation = 60;

    public IntPtr Handle { get; }

    private NativeProcess(IntPtr handle) => Handle = handle;

    public static NativeProcess? OpenLimited(int pid)
    {
        var handle = OpenProcess(QueryLimitedInformation, false, pid);
        return handle == IntPtr.Zero ? null : new NativeProcess(handle);
    }

    /// <summary>A process's command line (Windows 8.1+), or null when it cannot be read.</summary>
    public static string? CommandLine(int pid)
    {
        using var process = OpenLimited(pid);
        if (process is null)
            return null;
        NtQueryInformationProcess(process.Handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out var needed);
        if (needed <= 0 || needed > 1 << 20)
            return null;
        var buffer = Marshal.AllocHGlobal(needed);
        try
        {
            if (NtQueryInformationProcess(process.Handle, ProcessCommandLineInformation, buffer, needed, out _) != 0)
                return null;
            // UNICODE_STRING { ushort Length; ushort MaximumLength; (padding) IntPtr Buffer; }
            var length = (ushort)Marshal.ReadInt16(buffer);
            var text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            return text == IntPtr.Zero ? null : Marshal.PtrToStringUni(text, length / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose() => CloseHandle(Handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int length, out int returnLength);
}
