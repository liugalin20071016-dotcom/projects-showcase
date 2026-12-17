using System.Runtime.InteropServices;
using static ClaudePet.Native;

namespace ClaudePet;

/// <summary>
/// 全局低级键鼠钩子 + 焦点变化事件，跑在自己的线程和消息循环上，回调里只做最少的事就返回，
/// 不会拖慢系统输入。按键只通过事件交给界面线程做动画，这里不保存、不记录。
/// </summary>
internal sealed class InputHooks : IDisposable
{
    public event Action<string, bool>? KeyDown;    // KeyboardEvent.code + 当时是否按着 Shift，只在按下的那一下触发（不含自动重复）
    public event Action<int, int, int>? MouseDown; // 按键 0 左 1 右 2 中，屏幕坐标 x、y
    public event Action<int, int, int>? Wheel;     // 滚动方向 ±1，屏幕坐标 x、y
    public event Action? FocusChanged;

    private readonly Thread _thread;
    private uint _threadId;
    private IntPtr _kb, _ms, _focus, _fg;
    private readonly HookProc _kbProc, _msProc;
    private readonly WinEventProc _evProc;
    private readonly HashSet<uint> _down = new();
    private bool _shiftL, _shiftR, _ctrlL, _ctrlR;
    private readonly ManualResetEventSlim _started = new();

    /// <summary>这次按下 Ctrl 的时刻（Environment.TickCount64）。</summary>
    public long CtrlDownAt => Interlocked.Read(ref _ctrlDownAt);
    private long _ctrlDownAt;
    /// <summary>这次按住 Ctrl 期间又按了别的键（Ctrl+C 这类快捷键）。桌宠据此不把它当成"想摸桌宠"。</summary>
    public bool CtrlChord => Volatile.Read(ref _ctrlChord);
    private bool _ctrlChord;

    public InputHooks()
    {
        _kbProc = KeyboardProc;
        _msProc = MouseProc;
        _evProc = (_, _, _, _, _, _, _) => FocusChanged?.Invoke();
        _thread = new Thread(Run) { IsBackground = true, Name = "ClaudePet 输入钩子" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _started.Wait(3000);
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        var mod = GetModuleHandle(null);
        _kb = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, mod, 0);
        _ms = SetWindowsHookEx(WH_MOUSE_LL, _msProc, mod, 0);
        _focus = SetWinEventHook(EVENT_OBJECT_FOCUS, EVENT_OBJECT_FOCUS, IntPtr.Zero, _evProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        _fg = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _evProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        _started.Set();
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
        if (_kb != IntPtr.Zero) UnhookWindowsHookEx(_kb);
        if (_ms != IntPtr.Zero) UnhookWindowsHookEx(_ms);
        if (_focus != IntPtr.Zero) UnhookWinEvent(_focus);
        if (_fg != IntPtr.Zero) UnhookWinEvent(_fg);
    }

    public bool Installed => _kb != IntPtr.Zero && _ms != IntPtr.Zero;

    private IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                int msg = (int)wParam;
                bool ext = (k.flags & LLKHF_EXTENDED) != 0;
                uint id = (k.scanCode << 1) | (ext ? 1u : 0u) | (k.vkCode << 16);
                bool isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                if (k.vkCode == 0xA0) _shiftL = isDown;
                else if (k.vkCode == 0xA1) _shiftR = isDown;
                bool isCtrl = k.vkCode is 0xA2 or 0xA3 or 0x11;
                if (isDown)
                {
                    // 只在"从没按到按下"时触发；按住不放的自动重复不算
                    if (_down.Add(id))
                    {
                        if (isCtrl)
                        {
                            if (!_ctrlL && !_ctrlR) { Interlocked.Exchange(ref _ctrlDownAt, Environment.TickCount64); Volatile.Write(ref _ctrlChord, false); }
                            if (k.vkCode == 0xA3) _ctrlR = true; else _ctrlL = true;
                        }
                        else if (_ctrlL || _ctrlR) Volatile.Write(ref _ctrlChord, true);
                        // 截屏键会先发一个假的 Shift（扩展标志的 0x2A），忽略
                        if (!(ext && k.scanCode == 0x2A))
                        {
                            var code = KeyMap.ToCode(k.vkCode, k.scanCode, ext);
                            if (code != null) KeyDown?.Invoke(code, _shiftL || _shiftR);
                        }
                    }
                }
                else if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
                {
                    _down.Remove(id);
                    if (_down.Count > 32) _down.Clear();
                    if (isCtrl) { if (k.vkCode == 0xA3) _ctrlR = false; else _ctrlL = false; }
                }
            }
            catch { /* 钩子里绝不抛异常 */ }
        }
        return CallNextHookEx(_kb, nCode, wParam, lParam);
    }

    private IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                int msg = (int)wParam;
                if (msg != WM_MOUSEMOVE)
                {
                    var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    switch (msg)
                    {
                        case WM_LBUTTONDOWN: MouseDown?.Invoke(0, m.pt.X, m.pt.Y); break;
                        case WM_RBUTTONDOWN: MouseDown?.Invoke(1, m.pt.X, m.pt.Y); break;
                        case WM_MBUTTONDOWN: MouseDown?.Invoke(2, m.pt.X, m.pt.Y); break;
                        case WM_MOUSEWHEEL:
                        case WM_MOUSEHWHEEL:
                            short delta = (short)((m.mouseData >> 16) & 0xFFFF);
                            if (msg == WM_MOUSEWHEEL) Wheel?.Invoke(delta < 0 ? -1 : 1, m.pt.X, m.pt.Y);
                            break;
                    }
                }
                // 鼠标移动不在这里逐条转发（游戏鼠标每秒上千条），界面线程每帧读一次光标位置算位移。
            }
            catch { }
        }
        return CallNextHookEx(_ms, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(1000);
    }
}
