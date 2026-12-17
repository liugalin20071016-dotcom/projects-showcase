using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace AudioSwitch.Audio;

enum DeviceKind { Speaker, Headphones, Headset, Display, Bluetooth, Microphone, LineIn, Other }

sealed class AudioDevice
{
    public string Id = "";
    public bool IsInput;
    public string Name = "";          // 扬声器 / 麦克风阵列（用户在系统里改的名字也在这）
    public string Adapter = "";       // Realtek(R) Audio / USBAudio2.0
    public string FullName = "";      // 扬声器 (Realtek(R) Audio)
    public DeviceKind Kind;
    public bool IsDefault;            // 默认设备（游戏、音乐、视频用的那个）
    public bool IsDefaultComm;        // 默认通信设备（微信/QQ/会议软件用的那个）
    public int State = DeviceState.Active;   // 1 可用；4 不存在；8 拔出/蓝牙断开
}

sealed class AudioSession
{
    public string DeviceId = "", DeviceName = "", App = "";
    public uint Pid;
    public AudioSessionState State;
    public float Peak;               // 当前电平，> 0 表示此刻真的在出声
    public bool IsSystemSounds;
}

/// <summary>枚举音频设备、切换默认设备、读写主音量。所有调用都在 UI 线程上做。</summary>
sealed class AudioDevices : IDisposable
{
    readonly IMMDeviceEnumerator _enum = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
    readonly NotificationClient _notify;
    static Guid _ctx = Guid.NewGuid();   // 改音量时带上，回调里能认出是自己改的

    /// <summary>设备插拔、默认设备被别处改了、改名……在任意线程上触发。</summary>
    public event Action? Changed;
    /// <summary>默认设备变了（不管是谁改的），后台线程触发。</summary>
    public event Action<EDataFlow, ERole, string?>? DefaultChanged;
    /// <summary>设备状态变了（蓝牙断开/连上、插拔），后台线程触发。state 1 = 可用。</summary>
    public event Action<string, int>? StateChanged;

    public AudioDevices()
    {
        _notify = new NotificationClient(
            () => Changed?.Invoke(),
            (flow, role, id) => DefaultChanged?.Invoke(flow, role, id),
            (id, state) => StateChanged?.Invoke(id, state));
        _enum.RegisterEndpointNotificationCallback(_notify);
    }

    public void Dispose()
    {
        try { _enum.UnregisterEndpointNotificationCallback(_notify); } catch { }
    }

    public List<AudioDevice> List(bool input)
    {
        var flow = input ? EDataFlow.Capture : EDataFlow.Render;
        string? def = DefaultId(flow, ERole.Multimedia);
        string? comm = DefaultId(flow, ERole.Communications);
        var result = new List<AudioDevice>();
        _enum.EnumAudioEndpoints(flow, DeviceState.Active, out var col);
        col.GetCount(out uint n);
        for (uint i = 0; i < n; i++)
        {
            col.Item(i, out var dev);
            try
            {
                dev.GetId(out string id);
                var d = Describe(dev, id, input);
                d.IsDefault = id == def;
                d.IsDefaultComm = id == comm;
                result.Add(d);
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        Marshal.ReleaseComObject(col);
        // 系统返回的顺序随驱动变；按名字排，列表才不会每次跳来跳去
        return result.OrderBy(d => d.Name, StringComparer.CurrentCulture).ThenBy(d => d.Adapter, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>按 ID 取设备信息，断开的设备也能取到（用来说「谁断开了」）。</summary>
    public AudioDevice? Get(string id)
    {
        try
        {
            _enum.GetDevice(id, out var dev);
            try
            {
                dev.GetState(out int state);
                var d = Describe(dev, id, id.StartsWith("{0.0.1.", StringComparison.Ordinal));
                d.State = state;
                return d;
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        catch { return null; }
    }

    public string? DefaultId(EDataFlow flow, ERole role)
    {
        if (_enum.GetDefaultAudioEndpoint(flow, role, out var dev) != 0 || dev == null) return null;
        try { dev.GetId(out string id); return id; }
        finally { Marshal.ReleaseComObject(dev); }
    }

    /// <summary>设为默认设备。alsoComm = 同时设为默认通信设备（系统设置里点选设备也是两个一起改）。</summary>
    public void SetDefault(string id, bool alsoComm)
    {
        var pc = (IPolicyConfig)new PolicyConfigClientCo();
        try
        {
            Check(pc.SetDefaultEndpoint(id, ERole.Console));
            Check(pc.SetDefaultEndpoint(id, ERole.Multimedia));
            if (alsoComm) Check(pc.SetDefaultEndpoint(id, ERole.Communications));
        }
        finally { Marshal.ReleaseComObject(pc); }
    }

    /// <summary>只改「默认通信设备」（通话软件用的），不动默认设备。</summary>
    public void SetCommunications(string id)
    {
        var pc = (IPolicyConfig)new PolicyConfigClientCo();
        try { Check(pc.SetDefaultEndpoint(id, ERole.Communications)); }
        finally { Marshal.ReleaseComObject(pc); }
    }

    static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    // ---- 音量 ----

    public (float level, bool muted)? GetVolume(string id)
    {
        var v = Volume(id);
        if (v == null) return null;
        try
        {
            v.GetMasterVolumeLevelScalar(out float level);
            v.GetMute(out bool muted);
            return (level, muted);
        }
        catch { return null; }
        finally { Marshal.ReleaseComObject(v); }
    }

    public void SetLevel(string id, float level)
    {
        var v = Volume(id);
        if (v == null) return;
        try { v.SetMasterVolumeLevelScalar(Math.Max(0f, Math.Min(1f, level)), ref _ctx); }
        catch { }
        finally { Marshal.ReleaseComObject(v); }
    }

    public void SetMute(string id, bool mute)
    {
        var v = Volume(id);
        if (v == null) return;
        try { v.SetMute(mute, ref _ctx); }
        catch { }
        finally { Marshal.ReleaseComObject(v); }
    }

    IAudioEndpointVolume? Volume(string id)
    {
        try
        {
            _enum.GetDevice(id, out var dev);
            try
            {
                var iid = typeof(IAudioEndpointVolume).GUID;
                dev.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out object o);
                return (IAudioEndpointVolume)o;
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        catch { return null; }
    }

    // ---- 音频会话：哪个程序挂在哪个设备上 ----

    /// <summary>
    /// 列出每个设备上的程序会话。程序是开始播放时把声音流开在当时的默认设备上的：
    /// 支持「跟随默认设备」的程序切换后会自己挪过去，不支持的会一直留在旧设备上出声。
    /// </summary>
    public List<AudioSession> Sessions(bool input)
    {
        var result = new List<AudioSession>();
        _enum.EnumAudioEndpoints(input ? EDataFlow.Capture : EDataFlow.Render, DeviceState.Active, out var col);
        col.GetCount(out uint n);
        for (uint i = 0; i < n; i++)
        {
            col.Item(i, out var dev);
            IAudioSessionEnumerator? se = null;
            try
            {
                dev.GetId(out string devId);
                string devName = Describe(dev, devId, input).FullName;
                var iid = typeof(IAudioSessionManager2).GUID;
                dev.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out object o);
                var mgr = (IAudioSessionManager2)o;
                mgr.GetSessionEnumerator(out se);
                Marshal.ReleaseComObject(mgr);
                se.GetCount(out int count);
                for (int j = 0; j < count; j++)
                {
                    se.GetSession(j, out var s);
                    try
                    {
                        s.GetState(out var state);
                        s.GetProcessId(out uint pid);
                        float peak = 0;
                        if (s is IAudioMeterInformation meter) meter.GetPeakValue(out peak);
                        result.Add(new AudioSession
                        {
                            DeviceId = devId, DeviceName = devName, Pid = pid, State = state, Peak = peak,
                            IsSystemSounds = s.IsSystemSoundsSession() == 0,
                            App = pid == 0 ? "系统声音" : ProcessLabel(pid),
                        });
                    }
                    catch { }
                    finally { Marshal.ReleaseComObject(s); }
                }
            }
            catch (Exception e) { Log.Write("读取音频会话失败：" + e.Message); }
            finally
            {
                if (se != null) Marshal.ReleaseComObject(se);
                Marshal.ReleaseComObject(dev);
            }
        }
        Marshal.ReleaseComObject(col);
        return result;
    }

    /// <summary>程序的显示名：优先用 exe 的「文件说明」（抖音、微信），拿不到就用进程名。</summary>
    static string ProcessLabel(uint pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            try
            {
                var desc = p.MainModule?.FileVersionInfo.FileDescription;
                if (!string.IsNullOrWhiteSpace(desc)) return desc!.Trim();
            }
            catch { }
            return p.ProcessName;
        }
        catch { return "PID " + pid; }
    }

    // ---- 设备属性 ----

    static AudioDevice Describe(IMMDevice dev, string id, bool input)
    {
        var d = new AudioDevice { Id = id, IsInput = input };
        dev.OpenPropertyStore(0 /*STGM_READ*/, out var store);
        try
        {
            d.FullName = ReadString(store, PKey.FriendlyName) ?? "未知设备";
            d.Name = ReadString(store, PKey.DeviceDesc) ?? d.FullName;
            d.Adapter = ReadString(store, PKey.InterfaceName) ?? "";
            uint ff = ReadUInt(store, PKey.FormFactor) ?? 10;
            string bus = ReadString(store, PKey.EnumeratorName) ?? "";
            d.Kind = Classify(ff, bus, input);
        }
        finally { Marshal.ReleaseComObject(store); }
        return d;
    }

    static DeviceKind Classify(uint formFactor, string bus, bool input)
    {
        bool bt = bus.StartsWith("BTH", StringComparison.OrdinalIgnoreCase);
        switch (formFactor)
        {
            case 1: return DeviceKind.Speaker;
            case 3: return DeviceKind.Headphones;
            case 5: case 6: return DeviceKind.Headset;
            case 9: return DeviceKind.Display;           // HDMI / DP 显示器
            case 2: return input ? DeviceKind.LineIn : DeviceKind.Speaker;
            case 4: return DeviceKind.Microphone;
        }
        if (bt) return input ? DeviceKind.Headset : DeviceKind.Bluetooth;
        return input ? DeviceKind.Microphone : DeviceKind.Other;
    }

    static string? ReadString(IPropertyStore store, PropertyKey key)
    {
        if (store.GetValue(ref key, out var pv) != 0) return null;
        try { var s = pv.AsString(); return string.IsNullOrWhiteSpace(s) ? null : s; }
        finally { Ole32.PropVariantClear(ref pv); }
    }

    static uint? ReadUInt(IPropertyStore store, PropertyKey key)
    {
        if (store.GetValue(ref key, out var pv) != 0) return null;
        try { return pv.AsUInt(); }
        finally { Ole32.PropVariantClear(ref pv); }
    }
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class NotificationClient : IMMNotificationClient
{
    readonly Action _changed;
    readonly Action<EDataFlow, ERole, string?> _default;
    readonly Action<string, int> _state;
    public NotificationClient(Action changed, Action<EDataFlow, ERole, string?> defaultChanged, Action<string, int> stateChanged)
    { _changed = changed; _default = defaultChanged; _state = stateChanged; }
    public void OnDeviceStateChanged(string id, int newState) { _state(id, newState); _changed(); }
    public void OnDeviceAdded(string id) => _changed();
    public void OnDeviceRemoved(string id) => _changed();
    public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? id) { _default(flow, role, id); _changed(); }
    public void OnPropertyValueChanged(string id, PropertyKey key)
    {
        // 音量、格式等属性一直在变，只关心名字
        if (key.fmtid == PKey.FriendlyName.fmtid && (key.pid == 14 || key.pid == 2)) _changed();
    }
}
