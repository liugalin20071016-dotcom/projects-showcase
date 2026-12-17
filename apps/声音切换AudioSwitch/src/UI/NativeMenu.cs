using System;
using System.Collections.Generic;

namespace AudioSwitch.UI;

/// <summary>Win32 弹出菜单：Win11 下自带圆角、系统字体和动画，比 WinForms/WPF 菜单更像系统自己的。</summary>
sealed class NativeMenu : IDisposable
{
    readonly IntPtr _h = Native.CreatePopupMenu();
    readonly bool _owned;

    public NativeMenu() { _owned = true; }
    NativeMenu(bool owned) { _owned = owned; }

    static string Esc(string s) => s.Replace("&", "&&");

    public void Item(int id, string text, bool check = false, bool radio = false, bool enabled = true)
    {
        int f = Native.MF_STRING;
        if (check) f |= Native.MF_CHECKED | (radio ? Native.MF_RADIOCHECK : 0);
        if (!enabled) f |= Native.MF_GRAYED;
        Native.AppendMenu(_h, f, new IntPtr(id), Esc(text));
    }

    /// <summary>灰色的小标题（不可点）。</summary>
    public void Header(string text) => Native.AppendMenu(_h, Native.MF_STRING | Native.MF_GRAYED, IntPtr.Zero, Esc(text));

    public void Separator() => Native.AppendMenu(_h, Native.MF_SEPARATOR, IntPtr.Zero, null);

    public NativeMenu Sub(string text)
    {
        var s = new NativeMenu(false);   // 父菜单销毁时子菜单一起销毁
        Native.AppendMenu(_h, Native.MF_POPUP, s._h, Esc(text));
        return s;
    }

    /// <summary>在 (x, y) 弹出，阻塞到用户选完；返回选中的 id，取消返回 0。</summary>
    public int Show(IntPtr owner, int x, int y, bool anchorBottomRight = false)
    {
        Native.SetForegroundWindow(owner);
        int flags = Native.TPM_RETURNCMD | Native.TPM_RIGHTBUTTON;
        if (anchorBottomRight) flags |= Native.TPM_BOTTOMALIGN | Native.TPM_RIGHTALIGN;
        int cmd = Native.TrackPopupMenuEx(_h, flags, x, y, owner, IntPtr.Zero);
        Native.PostMessage(owner, Native.WM_NULL, IntPtr.Zero, IntPtr.Zero);
        return cmd;
    }

    public void Dispose()
    {
        if (_owned) Native.DestroyMenu(_h);
    }
}
