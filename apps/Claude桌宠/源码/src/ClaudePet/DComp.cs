using System.Runtime.InteropServices;

namespace ClaudePet;

// 最小化的 DirectComposition 互操作：只用到建设备、建窗口目标、建可视对象、提交。
// 窗口带 WS_EX_NOREDIRECTIONBITMAP，画面完全由这棵可视树提供，所以能按像素透明（地面阴影的半透明保得住）。

[ComImport, Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDCompositionDevice
{
    void Commit();
    void WaitForCommitCompletion();
    void GetFrameStatistics(IntPtr statistics);
    void CreateTargetForHwnd(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool topmost, out IDCompositionTarget target);
    void CreateVisual(out IDCompositionVisual visual);
}

[ComImport, Guid("eacdd04c-117e-4e17-88f4-d1b12b0e3d89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDCompositionTarget
{
    void SetRoot(IDCompositionVisual? visual);
}

[ComImport, Guid("4d93059d-097b-4651-9a60-f0f25116e2f3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDCompositionVisual
{
}

internal static class DComp
{
    [DllImport("dcomp.dll", PreserveSig = true)]
    private static extern int DCompositionCreateDevice2(IntPtr renderingDevice, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object device);

    public static IDCompositionDevice CreateDevice()
    {
        var iid = typeof(IDCompositionDevice).GUID;
        int hr = DCompositionCreateDevice2(IntPtr.Zero, ref iid, out object dev);
        Marshal.ThrowExceptionForHR(hr);
        return (IDCompositionDevice)dev;
    }
}
