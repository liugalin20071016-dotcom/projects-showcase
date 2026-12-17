using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace GeekFan.App;

/// <summary>
/// Live numbers for every GPU, the same source Task Manager uses: DXGI for the adapter list and sizes,
/// the "GPU Engine" / "GPU Adapter Memory" / "GPU Process Memory" performance counters for usage.
/// None of this creates a device, so a sleeping discrete GPU is not woken up just to be watched.
/// </summary>
internal sealed partial class GpuMonitor : IDisposable
{
    /// <summary>Every program above the noise floor is listed; this only guards against a runaway list.</summary>
    private const int TopProcesses = 40;
    private readonly Pdh.Query _query = new();
    private readonly IntPtr _engine;
    private readonly IntPtr _adapterDedicated;
    private readonly IntPtr _adapterShared;
    private readonly IntPtr _processDedicated;
    private readonly IntPtr _processShared;
    private List<Dxgi.Adapter> _adapters = Dxgi.Adapters();

    public GpuMonitor()
    {
        _engine = _query.Add(@"\GPU Engine(*)\Utilization Percentage");
        _adapterDedicated = _query.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        _adapterShared = _query.Add(@"\GPU Adapter Memory(*)\Shared Usage");
        _processDedicated = _query.Add(@"\GPU Process Memory(*)\Dedicated Usage");
        _processShared = _query.Add(@"\GPU Process Memory(*)\Shared Usage");
        // Utilization is a rate: it needs one sample to compare against.
        _query.Collect();
    }

    public JsonArray Read()
    {
        _query.Collect();
        var engines = Pdh.Values(_engine);
        var adapterDedicated = Pdh.Values(_adapterDedicated);
        var adapterShared = Pdh.Values(_adapterShared);
        var processDedicated = Pdh.Values(_processDedicated);
        var processShared = Pdh.Values(_processShared);

        // An adapter appearing in the counters but not in the cached list means the set changed (dock, driver reset).
        var seen = adapterDedicated.Keys.Select(LuidOf).Where(l => l is not null).ToHashSet();
        if (seen.Any(l => _adapters.All(a => !a.Luids.Contains(l!))))
            _adapters = Dxgi.Adapters();

        var names = ProcessNames();
        var result = new JsonArray();
        foreach (var adapter in _adapters)
        {
            // Task Manager's figure: each engine's busy time summed over processes, then the busiest engine.
            var perEngine = new Dictionary<string, double>();
            var perProcessUtil = new Dictionary<int, double>();
            foreach (var (instance, value) in engines)
            {
                var m = EngineInstance().Match(instance);
                if (!m.Success || !adapter.Luids.Contains(m.Groups["luid"].Value.ToLowerInvariant()))
                    continue;
                var engine = m.Groups["eng"].Value;
                perEngine[engine] = perEngine.GetValueOrDefault(engine) + value;
                var pid = int.Parse(m.Groups["pid"].Value);
                perProcessUtil[pid] = Math.Max(perProcessUtil.GetValueOrDefault(pid), value);
            }

            var perProcess = new Dictionary<string, (int Count, double Dedicated, double Shared, double Util)>(StringComparer.OrdinalIgnoreCase);
            void Add(int pid, double dedicated, double shared, double util)
            {
                var name = names.GetValueOrDefault(pid);
                if (name is null)
                    return;
                var current = perProcess.GetValueOrDefault(name);
                perProcess[name] = (current.Count, current.Dedicated + dedicated, current.Shared + shared, Math.Max(current.Util, util));
            }
            var pids = new HashSet<int>();
            // Windows sometimes reports impossible per-process values (seen: dwm at 136 GB on an 8 GB card
            // after dwm restarted, in Task Manager's counters too). Anything above the card's size is dropped.
            var dedicatedLimit = Math.Max(adapter.DedicatedBytes, 512 * MiB) * 1.05;
            var sharedLimit = adapter.SharedBytes > 0 ? adapter.SharedBytes * 1.05 : double.MaxValue;
            foreach (var (instance, value) in processDedicated)
            {
                if (value > dedicatedLimit)
                    continue;
                if (ProcessInstance().Match(instance) is { Success: true } m && adapter.Luids.Contains(m.Groups["luid"].Value.ToLowerInvariant()))
                {
                    var pid = int.Parse(m.Groups["pid"].Value);
                    pids.Add(pid);
                    Add(pid, value, 0, 0);
                }
            }
            foreach (var (instance, value) in processShared)
            {
                if (value > sharedLimit)
                    continue;
                if (ProcessInstance().Match(instance) is { Success: true } m && adapter.Luids.Contains(m.Groups["luid"].Value.ToLowerInvariant()))
                {
                    var pid = int.Parse(m.Groups["pid"].Value);
                    pids.Add(pid);
                    Add(pid, 0, value, 0);
                }
            }
            foreach (var (pid, util) in perProcessUtil)
            {
                pids.Add(pid);
                Add(pid, 0, 0, util);
            }
            foreach (var pid in pids)
            {
                if (names.GetValueOrDefault(pid) is { } name && perProcess.TryGetValue(name, out var p))
                    perProcess[name] = p with { Count = p.Count + 1 };
            }

            var processes = new JsonArray();
            foreach (var (name, p) in perProcess
                .Where(kv => kv.Value.Dedicated + kv.Value.Shared >= 16 * MiB || kv.Value.Util >= 1)
                .OrderByDescending(kv => adapter.Kind == "integrated" ? kv.Value.Dedicated + kv.Value.Shared : kv.Value.Dedicated)
                .ThenByDescending(kv => kv.Value.Util)
                .Take(TopProcesses))
            {
                processes.Add(new JsonObject
                {
                    ["name"] = name,
                    ["count"] = p.Count,
                    ["dedicatedMB"] = Math.Round(p.Dedicated / MiB),
                    ["sharedMB"] = Math.Round(p.Shared / MiB),
                    ["util"] = Math.Round(Math.Min(100, p.Util), 1),
                    ["protected"] = ProcessKiller.IsProtected(name)
                });
            }

            result.Add(new JsonObject
            {
                ["kind"] = adapter.Kind,
                ["name"] = adapter.Name,
                ["util"] = Math.Round(Math.Min(100, perEngine.Count == 0 ? 0 : perEngine.Values.Max()), 1),
                ["dedicatedUsedMB"] = Math.Round(Sum(adapterDedicated, adapter.Luids) / MiB),
                ["dedicatedTotalMB"] = Math.Round(adapter.DedicatedBytes / MiB),
                ["sharedUsedMB"] = Math.Round(Sum(adapterShared, adapter.Luids) / MiB),
                ["sharedTotalMB"] = Math.Round(adapter.SharedBytes / MiB),
                ["spilling"] = adapter.Kind == "discrete" && IsSpilling(
                    Sum(adapterDedicated, adapter.Luids) / MiB, adapter.DedicatedBytes / MiB, Sum(adapterShared, adapter.Luids) / MiB),
                ["processes"] = processes
            });
        }
        return result;
    }

    public void Dispose() => _query.Dispose();

    internal const double MiB = 1024 * 1024;

    /// <summary>
    /// A discrete GPU always keeps a few hundred MB in shared memory (upload buffers and the like; 261 MB was
    /// seen with the card 45 % full), so shared use alone is not an overflow. It is one once the card's own
    /// memory is nearly full and Windows has started moving allocations out to system RAM.
    /// </summary>
    internal static bool IsSpilling(double dedicatedUsedMB, double dedicatedTotalMB, double sharedUsedMB) =>
        dedicatedTotalMB > 0 && dedicatedUsedMB >= dedicatedTotalMB * 0.9 && sharedUsedMB >= 512;

    internal static double Sum(Dictionary<string, double> values, HashSet<string> luids) =>
        values.Where(kv => LuidOf(kv.Key) is { } l && luids.Contains(l)).Sum(kv => kv.Value);

    internal static string? LuidOf(string instance) =>
        LuidPart().Match(instance) is { Success: true } m ? m.Value.ToLowerInvariant() : null;

    private static Dictionary<int, string> ProcessNames()
    {
        var names = new Dictionary<int, string>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
                names[p.Id] = p.ProcessName;
        }
        return names;
    }

    [GeneratedRegex(@"luid_0x[0-9a-f]{8}_0x[0-9a-f]{8}", RegexOptions.IgnoreCase)]
    private static partial Regex LuidPart();

    [GeneratedRegex(@"^pid_(?<pid>\d+)_(?<luid>luid_0x[0-9a-f]{8}_0x[0-9a-f]{8})_phys_\d+_(?<eng>eng_\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex EngineInstance();

    [GeneratedRegex(@"^pid_(?<pid>\d+)_(?<luid>luid_0x[0-9a-f]{8}_0x[0-9a-f]{8})_phys_\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex ProcessInstance();
}

/// <summary>
/// The discrete GPU's memory alone: two counters with a handful of instances, cheap enough to read every
/// second with the window closed, which is what the overflow alert needs. No device is created.
/// </summary>
internal sealed class GpuMemoryWatch : IDisposable
{
    internal readonly record struct Sample(double DedicatedUsedMB, double DedicatedTotalMB, double SharedUsedMB)
    {
        public bool Spilling => GpuMonitor.IsSpilling(DedicatedUsedMB, DedicatedTotalMB, SharedUsedMB);
    }

    private readonly Pdh.Query _query = new();
    private readonly IntPtr _dedicated;
    private readonly IntPtr _shared;
    private List<Dxgi.Adapter> _adapters = Dxgi.Adapters();

    public GpuMemoryWatch()
    {
        _dedicated = _query.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        _shared = _query.Add(@"\GPU Adapter Memory(*)\Shared Usage");
    }

    /// <summary>Null when there is no discrete GPU.</summary>
    public Sample? Read()
    {
        _query.Collect();
        var dedicated = Pdh.Values(_dedicated);
        var shared = Pdh.Values(_shared);
        var seen = dedicated.Keys.Select(GpuMonitor.LuidOf).Where(l => l is not null).ToHashSet();
        if (seen.Any(l => _adapters.All(a => !a.Luids.Contains(l!))))
            _adapters = Dxgi.Adapters();
        if (_adapters.FirstOrDefault(a => a.Kind == "discrete") is not { } gpu)
            return null;
        return new Sample(
            Math.Round(GpuMonitor.Sum(dedicated, gpu.Luids) / GpuMonitor.MiB),
            Math.Round(gpu.DedicatedBytes / GpuMonitor.MiB),
            Math.Round(GpuMonitor.Sum(shared, gpu.Luids) / GpuMonitor.MiB));
    }

    public void Dispose() => _query.Dispose();
}

/// <summary>Lists GPUs through DXGI (no device is created).</summary>
internal static unsafe class Dxgi
{
    /// <summary>Some parts enumerate more than once (one LUID per display path); they are one GPU here.</summary>
    internal sealed record Adapter(HashSet<string> Luids, string Name, string Kind, double DedicatedBytes, double SharedBytes);

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    private const uint SoftwareAdapter = 2;
    private const uint VendorMicrosoft = 0x1414;
    private const uint VendorIntel = 0x8086;
    private const uint VendorAmd = 0x1002;
    private const uint VendorNvidia = 0x10DE;

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid riid, out IntPtr factory);

    public static List<Adapter> Adapters()
    {
        var list = new List<Adapter>();
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
        if (CreateDXGIFactory1(in iid, out var factory) < 0 || factory == IntPtr.Zero)
            return list;
        try
        {
            var vtbl = *(IntPtr**)factory;
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtbl[12];
            for (uint i = 0; ; i++)
            {
                IntPtr adapter;
                if (enumAdapters1(factory, i, &adapter) < 0)
                    break; // DXGI_ERROR_NOT_FOUND ends the list
                try
                {
                    var avtbl = *(IntPtr**)adapter;
                    var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, AdapterDesc1*, int>)avtbl[10];
                    AdapterDesc1 desc;
                    if (getDesc1(adapter, &desc) < 0 || (desc.Flags & SoftwareAdapter) != 0 || desc.VendorId == VendorMicrosoft)
                        continue;
                    var luid = $"luid_0x{(uint)desc.LuidHigh:x8}_0x{desc.LuidLow:x8}";
                    var name = new string(desc.Description).TrimEnd('\0').Trim();
                    if (list.FirstOrDefault(a => a.Name == name) is { } same)
                    {
                        same.Luids.Add(luid);
                        continue;
                    }
                    // Integrated parts report little or no dedicated memory and live on system RAM.
                    var kind = desc.VendorId == VendorNvidia || (desc.VendorId == VendorAmd && desc.DedicatedVideoMemory >= 1024u * 1024 * 1024)
                        ? "discrete"
                        : desc.VendorId is VendorIntel or VendorAmd ? "integrated" : "other";
                    list.Add(new Adapter([luid], name, kind, desc.DedicatedVideoMemory, desc.SharedSystemMemory));
                }
                finally
                {
                    Release(adapter);
                }
            }
        }
        finally
        {
            Release(factory);
        }
        // Discrete first, then integrated, so the page can rely on the order.
        return list.OrderBy(a => a.Kind switch { "discrete" => 0, "integrated" => 1, _ => 2 }).ToList();
    }

    private static void Release(IntPtr unknown)
    {
        var vtbl = *(IntPtr**)unknown;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2])(unknown);
    }
}

/// <summary>Minimal PDH wrapper for wildcard counters ("(*)" instances are re-expanded on every collect).</summary>
internal static unsafe class Pdh
{
    private const uint FormatDouble = 0x00000200;
    private const uint FormatNoCap100 = 0x00008000;
    private const int MoreData = unchecked((int)0x800007D2);

    [StructLayout(LayoutKind.Sequential)]
    private struct ValueItem
    {
        public IntPtr Name;
        public uint Status;
        public double Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);

    internal sealed class Query : IDisposable
    {
        private IntPtr _handle;

        public Query()
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _handle) != 0)
                _handle = IntPtr.Zero;
        }

        public IntPtr Add(string path) =>
            _handle != IntPtr.Zero && PdhAddEnglishCounterW(_handle, path, IntPtr.Zero, out var counter) == 0 ? counter : IntPtr.Zero;

        public void Collect()
        {
            if (_handle != IntPtr.Zero)
                PdhCollectQueryData(_handle);
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
                PdhCloseQuery(_handle);
            _handle = IntPtr.Zero;
        }
    }

    /// <summary>Instance name → value; instances that failed this round are left out.</summary>
    public static Dictionary<string, double> Values(IntPtr counter)
    {
        var values = new Dictionary<string, double>();
        if (counter == IntPtr.Zero)
            return values;
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(counter, FormatDouble | FormatNoCap100, ref size, out _, IntPtr.Zero) != MoreData || size == 0)
            return values;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, FormatDouble | FormatNoCap100, ref size, out var count, buffer) != 0)
                return values;
            var items = (ValueItem*)buffer;
            for (var i = 0; i < count; i++)
            {
                if (items[i].Status > 1) // 0 = valid, 1 = new data
                    continue;
                var name = Marshal.PtrToStringUni(items[i].Name);
                if (name is not null)
                    values[name] = values.GetValueOrDefault(name) + items[i].Value;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return values;
    }
}
