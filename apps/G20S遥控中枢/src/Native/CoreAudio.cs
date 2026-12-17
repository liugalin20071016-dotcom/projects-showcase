using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace G20SHub.Native;

/// <summary>
/// 系统自带的 Core Audio（MMDevice API）+ 未公开的 IPolicyConfig。IPolicyConfig 是 Windows「声音」控制面板自己用的接口
/// （Win7–Win11 布局不变，EarTrumpet / SoundSwitch 等也用它）：禁用 / 启用录音设备、设默认设备，都不需要管理员权限。
/// 禁用的效果和在「声音」面板里右键「禁用」一样：所有程序都看不到这个设备，Windows 自动改用其他麦克风；状态由系统保存，接收器拔插后仍然有效。
/// </summary>
static class CoreAudio
{
    public const int Render = 0, Capture = 1;
    public const int StateActive = 1, StateDisabled = 2, StateNotPresent = 4, StateUnplugged = 8;

    /// <summary>端点 ID、名字（如「麦克风 (USBAudio2.0)」）、所属硬件（如 {1}.USB\VID_4842&amp;PID_0001&amp;MI_00\…）、状态。</summary>
    public sealed record Endpoint(string Id, string Name, string Hardware, int State);

    static readonly PropertyKey FriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    static readonly PropertyKey HardwareId = new(new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc"), 2);

    // ERole：eConsole / eMultimedia / eCommunications。设默认设备时三个都设，和「声音」面板的「设为默认设备」+「默认通信设备」一致
    static readonly int[] Roles = { 0, 1, 2 };

    public static List<Endpoint> List(int flow, int stateMask)
    {
        var list = new List<Endpoint>();
        var en = Enumerator();
        en.EnumAudioEndpoints(flow, stateMask, out var col);
        col.GetCount(out uint n);
        for (uint i = 0; i < n; i++)
        {
            col.Item(i, out var dev);
            dev.GetId(out string id);
            dev.GetState(out int state);
            dev.OpenPropertyStore(0, out var props);
            list.Add(new Endpoint(id, ReadString(props, FriendlyName), ReadString(props, HardwareId), state));
        }
        return list;
    }

    /// <summary>当前默认设备（role 0 = 控制台 / 1 = 多媒体 / 2 = 通信），没有时返回 null。</summary>
    public static string Default(int flow, int role)
    {
        try
        {
            Enumerator().GetDefaultAudioEndpoint(flow, role, out var dev);
            dev.GetId(out string id);
            return id;
        }
        catch (COMException)
        {
            return null;  // E_NOTFOUND：一个可用设备都没有
        }
    }

    public static void SetDefault(string id)
    {
        foreach (var role in Roles)
            SetDefault(id, role);
    }

    public static void SetDefault(string id, int role) => Check(Policy().SetDefaultEndpoint(id, role), "设默认设备");

    /// <summary>启用 / 禁用一个端点（= 「声音」面板里的启用 / 禁用）。</summary>
    public static void SetEnabled(string id, bool enabled) =>
        Check(Policy().SetEndpointVisibility(id, enabled ? 1 : 0), enabled ? "启用设备" : "禁用设备");

    static void Check(int hr, string what)
    {
        if (hr < 0)
            throw new InvalidOperationException($"{what}失败 0x{hr:X8}");
    }

    static IMMDeviceEnumerator Enumerator() =>
        (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));

    static IPolicyConfig Policy() =>
        (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")));

    static string ReadString(IPropertyStore props, PropertyKey key)
    {
        var pv = new PropVariant();
        try
        {
            props.GetValue(ref key, out pv);
            return pv.vt == 31 ? Marshal.PtrToStringUni(pv.ptr) ?? "" : "";  // VT_LPWSTR
        }
        catch (COMException)
        {
            return "";
        }
        finally
        {
            PropVariantClear(ref pv);
        }
    }

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PropVariant pv);

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey
    {
        public Guid fmtid;
        public int pid;
        public PropertyKey(Guid fmtid, int pid) { this.fmtid = fmtid; this.pid = pid; }
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr ptr;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        void OpenPropertyStore(int access, out IPropertyStore properties);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
    }

    /// <summary>只用到最后两个方法，前面的占位保持虚表顺序。</summary>
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr format);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int isDefault, IntPtr format);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, int isDefault, IntPtr defaultPeriod, IntPtr minPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr period);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr key, IntPtr value);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }
}
