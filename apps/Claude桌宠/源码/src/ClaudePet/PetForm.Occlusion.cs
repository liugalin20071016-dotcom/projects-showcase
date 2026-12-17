using System.Text;
using static ClaudePet.Native;

namespace ClaudePet;

/// <summary>
/// 减少遮挡（右键菜单里三个开关，默认都开）：
/// 1. 靠近就变透明：光标靠近画面时淡到 FadeOpacity（默认 30%，和「身后画面变化时变透明」同一档），整个窗口点穿；只有按住 Ctrl 才恢复实体（摸、拖、Ctrl+滚轮、看额度小窗）。
///    Ctrl 要单独按住约 0.2 秒、中间没按别的键才算——Ctrl+C、Ctrl+V 这类快捷键不会让它突然变实。
/// 2. 贴边：拖到屏幕底边 / 左右边缘松手就贴过去，平时缩进去（底边藏下半截到任务栏后面，左右只露一半）；
///    等你批准、干完活了、或者按住 Ctrl 光标碰到它时探出来。
///    做法：窗口始终完整落在那块屏幕的工作区里（DPI 不会乱跳、也不会漏到相邻的显示器上），
///    整幅画面在窗口里平移，超出窗口的部分自然被裁掉。
/// 3. 全屏时自动隐藏：前台窗口盖满了桌宠所在的那块屏幕（视频、PPT 放映、游戏），或者系统报告 D3D 独占全屏 / 演示模式。
/// </summary>
internal sealed partial class PetForm
{
    private const int CtrlHoldMs = 200;       // 单独按住 Ctrl 这么久才算"想摸它"
    private const double BottomHide = 0.42;   // 贴底边时，藏到任务栏后面的那截占画面高度的比例
    private const double SideShow = 0.5;      // 贴左右边时露出来的比例
    private const int PeekLingerMs = 700;     // 探出来的理由没了以后，再等这么久才缩回去

    // 画面外框（键盘 + 鼠标 + 螃蟹在窗口里占的范围，0..1），网页量好后发来；量到之前先用个大概值
    private double _bl = 0.12, _bt = 0.08, _br = 0.88, _bb = 0.92;
    private double _sx, _sy;                  // 整幅画面现在在窗口里平移了多少（按窗口宽高的比例）
    private bool _peek, _layoutInit;
    private long _peekHold, _cheerUntil;
    private string _hubState = "idle";
    private bool _ghost, _near, _menuOpen;
    private bool _ctrlWas;
    private long _ctrlSeenAt;
    private Rectangle _lastWa;
    private long _lastWaCheck;

    private bool _fsHidden;
    private int _fsHits;
    private long _lastFs, _lastQuns;
    private bool _quns;
    private uint _shellPid;
    private bool _shellPidIsShell;

    private string DockSide => _s.EdgeDock ? _s.Dock : "none";
    private double FadeAlpha => Math.Clamp(_s.FadeOpacity, 0.05, 0.9);
    private int Px(int logical) => logical * DeviceDpi / 96;

    private void OnHubState(string s, bool cheer)
    {
        _hubState = s;
        if (cheer) _cheerUntil = Environment.TickCount64 + 4000; // 欢呼约 2.8 秒，多留一点
    }

    /// <summary>网页量出来的画面外框。变了就按新外框重新贴边。</summary>
    private void OnBox(double l, double t, double r, double b)
    {
        if (!(r > l && b > t)) return;
        if (Math.Abs(l - _bl) + Math.Abs(t - _bt) + Math.Abs(r - _br) + Math.Abs(b - _bb) < 0.002) return;
        _bl = l; _bt = t; _br = r; _bb = b;
        if (DockSide != "none") Relayout(false);
    }

    /// <summary>贴在某条边上时，画面在窗口里该平移多少。peek = 探出来。</summary>
    private (double x, double y) ShiftFor(string side, bool peek) => side switch
    {
        // 键盘底边贴着窗口底边（= 任务栏上沿）；缩进去时再往下沉一截
        "bottom" => (0, 1 - _bb + (peek ? 0 : BottomHide * (_bb - _bt))),
        // 画面左沿贴着屏幕左边；缩进去时往外推一半
        "left" => (-_bl - (peek ? 0 : (1 - SideShow) * (_br - _bl)), 0),
        "right" => (1 - _br + (peek ? 0 : (1 - SideShow) * (_br - _bl)), 0),
        _ => (0, 0),
    };

    private static int SafeClamp(int v, int min, int max) => max < min ? min : Math.Clamp(v, min, max);

    /// <summary>贴边时窗口的位置：整个窗口落在工作区里、贴着那条边。</summary>
    private static Point DockLocation(string side, Rectangle wa, Size sz, Point loc) => side switch
    {
        "bottom" => new Point(SafeClamp(loc.X, wa.Left, wa.Right - sz.Width), wa.Bottom - sz.Height),
        "left" => new Point(wa.Left, SafeClamp(loc.Y, wa.Top, wa.Bottom - sz.Height)),
        "right" => new Point(wa.Right - sz.Width, SafeClamp(loc.Y, wa.Top, wa.Bottom - sz.Height)),
        _ => loc,
    };

    /// <summary>挪窗口 + 改画面平移。窗口挪了的话，让网页先瞬移到"画面在屏幕上不动"的等效起点，再动画过去。</summary>
    private void SetLayout(Point loc, (double x, double y) shift, bool anim)
    {
        var old = Location;
        var sz = Size;
        bool moved = loc != old;
        double fx = _sx + (old.X - loc.X) / (double)sz.Width, fy = _sy + (old.Y - loc.Y) / (double)sz.Height;
        bool changed = moved || Math.Abs(shift.x - _sx) > 1e-4 || Math.Abs(shift.y - _sy) > 1e-4;
        if (moved) Location = loc;
        _sx = shift.x; _sy = shift.y;
        if (changed)
        {
            if (moved && anim) Post(new { t = "dock", x = _sx, y = _sy, fx, fy, a = true });
            else Post(new { t = "dock", x = _sx, y = _sy, a = anim });
            _lastCur = new Point(int.MinValue, int.MinValue); // 让下一帧把光标坐标按新的平移重发
        }
        if (moved || _s.X != loc.X || _s.Y != loc.Y) { _s.X = loc.X; _s.Y = loc.Y; _s.Save(); }
    }

    /// <summary>按当前贴的边重新摆好（工作区变了、大小变了、外框变了）。</summary>
    private void Relayout(bool anim, Rectangle? workArea = null)
    {
        string side = DockSide;
        if (side == "none" || !IsHandleCreated) return;
        var wa = workArea ?? Screen.FromRectangle(Bounds).WorkingArea;
        _lastWa = wa;
        SetLayout(DockLocation(side, wa, Size, Location), ShiftFor(side, _peek), anim);
    }

    /// <summary>画面（带着当前平移）在屏幕上的范围；clip = 只算窗口里露出来的部分。</summary>
    private Rectangle ContentRect(bool clip)
    {
        var b = Bounds;
        var r = Rectangle.FromLTRB(
            (int)Math.Floor(b.Left + (_bl + _sx) * b.Width), (int)Math.Floor(b.Top + (_bt + _sy) * b.Height),
            (int)Math.Ceiling(b.Left + (_br + _sx) * b.Width), (int)Math.Ceiling(b.Top + (_bb + _sy) * b.Height));
        return clip ? Rectangle.Intersect(r, b) : r;
    }

    /// <summary>松手后：画面离工作区的底边 / 左右边不到 32 像素（或者已经伸出去了）就贴过去，否则不贴。</summary>
    private void Snap(Screen scr)
    {
        var c = ContentRect(false);
        var wa = scr.WorkingArea;
        int T = Px(32);
        string side = "none";
        int best = 0;
        if (_s.EdgeDock)
        {
            int oB = c.Bottom - (wa.Bottom - T), oL = wa.Left + T - c.Left, oR = c.Right - (wa.Right - T);
            if (oB > best) { best = oB; side = "bottom"; }
            if (oL > best) { best = oL; side = "left"; }
            if (oR > best) { best = oR; side = "right"; }
        }
        _s.Dock = side;
        if (side == "none")
        {
            // 不贴边：把平移折算进窗口位置，画面在屏幕上不动
            var sz = Size;
            SetLayout(new Point(Left + (int)Math.Round(_sx * sz.Width), Top + (int)Math.Round(_sy * sz.Height)), (0, 0), false);
            _s.Save();
            return;
        }
        _peek = true;
        _peekHold = Environment.TickCount64 + PeekLingerMs;
        Relayout(true, wa);
        _s.Save();
    }

    private void AfterDrop() => Snap(Screen.FromPoint(Cursor.Position));

    private void SetEdgeDock(bool on)
    {
        _s.EdgeDock = on;
        if (!on && _s.Dock != "none")
        {
            // 关掉贴边：停在"探出来"的样子，画面完整露出来
            var sh = ShiftFor(_s.Dock, true);
            var sz = Size;
            _s.Dock = "none";
            SetLayout(new Point(Left + (int)Math.Round(sh.x * sz.Width), Top + (int)Math.Round(sh.y * sz.Height)), (0, 0), false);
        }
        else if (on) Snap(Screen.FromRectangle(Bounds));
        _s.Save();
    }

    private void ResetPosition()
    {
        _s.X = _s.Y = null;
        _s.Dock = "none";
        SetLayout(InitialLocation(Size), (0, 0), false);
        Snap(Screen.FromRectangle(Bounds)); // 默认位置就在任务栏上方，贴边开着的话直接坐到任务栏上
        _s.Save();
    }

    /// <summary>页面刚加载好 / 重新显示：把幽灵和平移状态补发给网页。第一次还要按保存的贴边位置摆好。</summary>
    private void ResendOcclusion()
    {
        if (!_layoutInit)
        {
            _layoutInit = true;
            if (DockSide != "none") { _peek = false; Relayout(false); }
        }
        Post(new { t = "ghost", on = _ghost, a = FadeAlpha });
        Post(new { t = "dock", x = _sx, y = _sy, a = false });
        Post(new { t = "measure" });
    }

    /// <summary>每帧（16ms）：判断 Ctrl、光标是否靠近，决定幽灵和探头。都是几个系统调用，不碰渲染。</summary>
    private void OcclusionTick(long now)
    {
        GetCursorPos(out var p);
        var cur = new Point(p.X, p.Y);

        // Ctrl：单独按住 CtrlHoldMs 毫秒，期间没按别的键（Ctrl+C 之类）才算
        bool ctrl = (GetAsyncKeyState(0x11) & 0x8000) != 0;
        if (ctrl && !_ctrlWas) _ctrlSeenAt = now;
        _ctrlWas = ctrl;
        var hk = _hooks;
        bool hookFresh = hk is { Installed: true } && hk.CtrlDownAt >= _ctrlSeenAt - 150;
        long downAt = hookFresh ? hk!.CtrlDownAt : _ctrlSeenAt;
        bool ctrlSolid = ctrl && !(hookFresh && hk!.CtrlChord) && now - downAt >= CtrlHoldMs;

        // 靠近：看画面露在外面的部分，外扩一点；已经算靠近了就多留些余量，免得在边上来回闪
        var vis = ContentRect(true);
        int m = _near ? Px(28) : Px(10);
        var zone = Rectangle.Inflate(vis, m, m);
        _near = vis.Width > 0 && vis.Height > 0 && zone.Contains(cur);

        bool hold = _mouseDownHere || _dragging;
        // 两种淡出统一一档：光标靠近（GhostNear），或者身后的画面在变（FadeOnChange），满足一个就淡到 FadeOpacity
        bool nearGhost = _s.GhostNear && _near;
        bool behind = BehindTick(now, cur, ctrlSolid, hold);
        bool ghost = (nearGhost || behind) && !ctrlSolid && !hold;
        if (ghost) _ghostBehindOnly = !nearGhost;
        if (ghost != _ghost)
        {
            _ghost = ghost;
            // 身后静止后的恢复慢一点（0.9 秒）；靠近 / 按 Ctrl 引起的照旧干脆利落
            bool slow = !ghost && _ghostBehindOnly && !ctrlSolid && !hold;
            Post(new { t = "ghost", on = ghost, a = FadeAlpha, slow });
            if (!_mouseDownHere) ApplyHit();
#if !FAMILY
            UpdateTip(true);
#endif
        }

        string side = DockSide;
        if (side == "none") return;
        bool want = _hubState == "waiting" || now < _cheerUntil || (ctrlSolid && _near) || hold || _menuOpen;
        if (want) _peekHold = now + PeekLingerMs;
        bool peek = want || now < _peekHold;
        if (peek != _peek)
        {
            _peek = peek;
            SetLayout(Location, ShiftFor(side, peek), true);
        }
        // 任务栏挪了、改了分辨率 / 缩放：每秒看一眼工作区，变了就重新贴
        if (!hold && now - _lastWaCheck > 1000)
        {
            _lastWaCheck = now;
            if (Screen.FromRectangle(Bounds).WorkingArea != _lastWa) Relayout(false);
        }
    }

    // ---------------- 全屏时自动隐藏 ----------------

    private void FullscreenTick(long now)
    {
        if (now - _lastFs < 500) return;
        _lastFs = now;
        bool fs = _s.HideFullscreen && !_dragging && !_mouseDownHere && DetectFullscreen();
        // 连续两次（约 0.8 秒）都是全屏才藏，Alt+Tab 一闪而过的不算；退出全屏马上回来
        if (fs && ++_fsHits < 2) return;
        if (!fs) _fsHits = 0;
        if (fs == _fsHidden) return;
        _fsHidden = fs;
        ApplyShown();
    }

    private bool DetectFullscreen()
    {
        // 系统自己报告的：D3D 独占全屏（游戏）、演示模式。这个查询要问 Shell，比较贵，每 2 秒才问一次
        long now = Environment.TickCount64;
        if (now - _lastQuns > 2000) { _lastQuns = now; _quns = SHQueryUserNotificationState(out int q) == 0 && (q == 3 || q == 4); }
        if (_quns) return true;

        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == Handle) return false;
        if (!IsWindowVisible(fg) || IsIconic(fg) || IsZoomed(fg)) return false; // 普通最大化的窗口（任务栏自动隐藏时也会盖满屏）不算
        if (DwmGetWindowAttribute(fg, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        if (!GetWindowRect(fg, out var r)) return false;
        var mon = Screen.FromHandle(fg).Bounds;
        if (r.Left > mon.Left || r.Top > mon.Top || r.Right < mon.Right || r.Bottom < mon.Bottom) return false;
        // 只管桌宠所在的那块屏幕：另一块屏上放视频不碍事
        if (Screen.FromRectangle(Bounds).Bounds != mon) return false;

        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;
        var sb = new StringBuilder(64);
        GetClassName(fg, sb, sb.Capacity);
        var cls = sb.ToString();
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame" or "ForegroundStaging" or "Windows.UI.Core.CoreWindow")
            return false;
        return !IsShellProcess(pid);
    }

    /// <summary>桌面、开始菜单、任务视图、锁屏这些系统界面盖满屏也不算全屏程序。只在矩形判断通过后才查，结果按进程缓存。</summary>
    private bool IsShellProcess(uint pid)
    {
        if (pid == _shellPid) return _shellPidIsShell;
        bool shell = false;
        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            shell = proc.ProcessName.ToLowerInvariant() is "explorer" or "shellexperiencehost" or "startmenuexperiencehost"
                or "searchhost" or "searchapp" or "lockapp" or "textinputhost" or "shellhost";
        }
        catch { }
        _shellPid = pid; _shellPidIsShell = shell;
        return shell;
    }
}
