using System.Runtime.InteropServices;
using static ClaudePet.Native;

namespace ClaudePet;

/// <summary>
/// 身后画面一变就淡出（右键菜单「身后画面变化时变透明」，自用版默认开、家用版默认关）：
/// - 窗口设 WDA_EXCLUDEFROMCAPTURE：截屏时看到的是它身后的画面，不会把自己截进去（代价：截图、录屏、共享屏幕里也看不到桌宠）。
/// - 后台线程每秒 4 次，用 GDI 把画面外框露在外面的那一块（ContentRect）直接缩成一张小灰度图（每格约 8 逻辑像素见方），和上一张比。
/// - 滤掉小变化：光标附近的格子不算；一帧里变了很多格（视频、滚动）算「在变」；或者最近约 1.5 秒里累计变过的格子够多（在它身后打字）也算。
///   光标闪烁、时钟跳秒这种来回只动那几格的，累计也到不了门槛。
/// - 「在变」就和「靠近就变透明」走同一条路：淡到 FadeOpacity（默认 30%）、整个窗口点穿；身后连续静止 FadeStillSeconds（默认 3 秒）后慢慢恢复。
/// - 不盯的时候：桌宠藏起来（用户隐藏 / 全屏时自动隐藏）、锁屏、拖动 / 按住 / 按住 Ctrl 想摸它、菜单或额度小窗开着。
/// 截到的画面只在内存里比对（两张小灰度图），不存盘、不外传、不写日志。
/// </summary>
internal sealed partial class PetForm
{
    private const int WatchPeriodMs = 250;     // 每秒 4 次
    private const int CellLogical = 8;         // 小图每格约 8×8 逻辑像素
    private const int DiffThreshold = 12;      // 一格的平均灰度变了这么多（0..255）才算这一格变了
    private const int WindowFrames = 6;        // 累计窗口：最近 6 帧（约 1.5 秒）

    private bool _affinityOn, _affinityWarned;
    private bool _ghostBehindOnly;             // 现在的淡出只是因为身后在变（恢复时慢慢来）
    private System.Threading.Timer? _watchTimer;
    private readonly object _watchLock = new();
    // UI 线程写、后台线程读
    private bool _watchWant;
    private Rectangle _watchRect;
    private Point _watchCur;
    private int _watchDpi = 96;
    // 后台线程写、UI 线程读
    private long _behindAt = long.MinValue / 2;

    // 后台线程自己的
    private IntPtr _wDc, _wBmp, _wOld, _wBits;
    private int _wW, _wH;
    private byte[] _wPrev = Array.Empty<byte>(), _wCur = Array.Empty<byte>();
    private int[] _wPix = Array.Empty<int>();
    private byte[] _wHist = Array.Empty<byte>();     // 每格：最近 WindowFrames 帧里变了几次
    private ulong[][] _wRing = Array.Empty<ulong[]>(); // 每帧哪些格变了（位图），用来把旧帧的计数减掉
    private int _wRingPos, _wFrames;
    private Rectangle _wLastRect;
    private Point _wLastCur;

    /// <summary>开关变了 / 窗口建好了：设置不进截图，启动或停掉后台检测。</summary>
    private void ApplyBehindWatch()
    {
        if (!IsHandleCreated) return;
        bool want = _s.FadeOnChange;
        if (want != _affinityOn)
        {
            bool ok = SetWindowDisplayAffinity(Handle, want ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
            _affinityOn = want && ok;
            if (want && !ok && !_affinityWarned)
            {
                _affinityWarned = true;   // 老系统（Win10 2004 以前）不支持：截图会把桌宠自己截进去，这个功能就不开
                _tray.ShowBalloonTip(5000, "ClaudePet", "这台电脑的 Windows 版本不支持「身后画面变化时变透明」（需要 Win10 2004 以上），这个功能先不开。", ToolTipIcon.Warning);
            }
        }
        if (_affinityOn && _watchTimer == null)
            _watchTimer = new System.Threading.Timer(_ => WatchCapture(), null, WatchPeriodMs, WatchPeriodMs);
        else if (!_affinityOn && _watchTimer != null)
        {
            _watchTimer.Dispose(); _watchTimer = null;
            lock (_watchLock) _watchWant = false;
            Interlocked.Exchange(ref _behindAt, long.MinValue / 2);
        }
    }

    /// <summary>每帧（UI 线程）：告诉后台要截哪一块、现在要不要盯；返回「身后在变」是否成立。</summary>
    private bool BehindTick(long now, Point cur, bool ctrlSolid, bool hold)
    {
        if (!_affinityOn) return false;
        bool want = PetShown && Visible && !_locked && !hold && !ctrlSolid && !_menuOpen
#if !FAMILY
                    && _tip is not { Visible: true }
#endif
                    ;
        var r = want ? ContentRect(true) : Rectangle.Empty;
        if (r.Width < 16 || r.Height < 16) want = false;
        lock (_watchLock) { _watchWant = want; _watchRect = r; _watchCur = cur; _watchDpi = DeviceDpi; }
        if (!want) return false;
        long still = (long)(Math.Clamp(_s.FadeStillSeconds, 0.5, 30) * 1000);
        return now - Interlocked.Read(ref _behindAt) < still;
    }

    /// <summary>桌宠没显示（隐藏、全屏时藏起来、还没加载好）：后台别截了。</summary>
    private void BehindIdle()
    {
        if (_watchTimer == null) return;
        lock (_watchLock) _watchWant = false;
    }

    // ---------------- 后台线程 ----------------

    private int _wBusy;
    private void WatchCapture()
    {
        if (Interlocked.Exchange(ref _wBusy, 1) == 1) return;
        try
        {
            bool want; Rectangle r; Point cur; int dpi;
            lock (_watchLock) { want = _watchWant; r = _watchRect; cur = _watchCur; dpi = _watchDpi; }
            if (!want) { _wFrames = 0; return; }   // 不盯的时候丢掉上一帧，恢复后从头比
            int cell = Math.Max(4, CellLogical * dpi / 96);
            int gw = Math.Clamp((r.Width + cell - 1) / cell, 4, 128), gh = Math.Clamp((r.Height + cell - 1) / cell, 4, 96);
            if (gw != _wW || gh != _wH) { AllocGrid(gw, gh); _wFrames = 0; }
            // 外框挪了 / 变了（贴边探头、缩放、拖走）：这一帧只当新起点，不比
            bool moved = r != _wLastRect;
            _wLastRect = r;

            IntPtr sdc = GetDC(IntPtr.Zero);
            if (sdc == IntPtr.Zero) return;
            try
            {
                SetStretchBltMode(_wDc, HALFTONE);
                SetBrushOrgEx(_wDc, 0, 0, IntPtr.Zero);
                if (!StretchBlt(_wDc, 0, 0, gw, gh, sdc, r.Left, r.Top, r.Width, r.Height, SRCCOPY)) return;
                GdiFlush();
            }
            finally { ReleaseDC(IntPtr.Zero, sdc); }

            int n = gw * gh;
            Marshal.Copy(_wBits, _wPix, 0, n);
            for (int i = 0; i < n; i++)
            {
                int p = _wPix[i];
                _wCur[i] = (byte)((((p >> 16) & 255) * 77 + ((p >> 8) & 255) * 150 + (p & 255) * 29) >> 8);
            }
            if (_wFrames == 0 || moved)
            {
                (_wPrev, _wCur) = (_wCur, _wPrev);
                ClearHistory();
                _wFrames = 1; _wLastCur = cur;
                return;
            }

            // 光标附近（现在和上一帧的位置，各外扩约 24 逻辑像素）的格子不算
            int pad = 24 * dpi / 96;
            var c1 = Rectangle.Inflate(new Rectangle(cur.X - r.Left, cur.Y - r.Top, 1, 1), pad, pad);
            var c2 = Rectangle.Inflate(new Rectangle(_wLastCur.X - r.Left, _wLastCur.Y - r.Top, 1, 1), pad, pad);
            _wLastCur = cur;
            double sx = r.Width / (double)gw, sy = r.Height / (double)gh;

            var bits = _wRing[_wRingPos];
            // 先把这一格位置上最老那帧的记录减掉
            for (int w = 0; w < bits.Length; w++)
            {
                ulong b = bits[w];
                while (b != 0) { int k = System.Numerics.BitOperations.TrailingZeroCount(b); b &= b - 1; _wHist[w * 64 + k]--; }
                bits[w] = 0;
            }
            int now1 = 0, union = 0;
            for (int y = 0; y < gh; y++)
            {
                int py0 = (int)(y * sy), py1 = (int)((y + 1) * sy);
                for (int x = 0; x < gw; x++)
                {
                    int i = y * gw + x;
                    if (Math.Abs(_wCur[i] - _wPrev[i]) > DiffThreshold)
                    {
                        int px0 = (int)(x * sx), px1 = (int)((x + 1) * sx);
                        var cr = Rectangle.FromLTRB(px0, py0, px1, py1);
                        if (!cr.IntersectsWith(c1) && !cr.IntersectsWith(c2))
                        {
                            now1++;
                            bits[i >> 6] |= 1UL << (i & 63);
                            _wHist[i]++;
                        }
                    }
                    if (_wHist[i] > 0) union++;
                }
            }
            _wRingPos = (_wRingPos + 1) % WindowFrames;
            (_wPrev, _wCur) = (_wCur, _wPrev);

            // 一帧里变了很多（视频、滚动、切窗口）；或者最近约 1.5 秒累计变过的格子够多（在身后打字）。
            // 光标闪烁（1～2 格）、时钟跳秒（同一小块几格来回变）两条都到不了。
            bool big = now1 >= Math.Max(8, n * 3 / 100);
            bool spread = union >= Math.Max(12, n * 2 / 100);
            if (big || spread) Interlocked.Exchange(ref _behindAt, Environment.TickCount64);
        }
        catch { }
        finally { Interlocked.Exchange(ref _wBusy, 0); }
    }

    private void AllocGrid(int gw, int gh)
    {
        FreeGrid();
        IntPtr sdc = GetDC(IntPtr.Zero);
        try
        {
            _wDc = CreateCompatibleDC(sdc);
            var bmi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = gw, biHeight = -gh, biPlanes = 1, biBitCount = 32 };
            _wBmp = CreateDIBSection(sdc, ref bmi, 0, out _wBits, IntPtr.Zero, 0);
            _wOld = SelectObject(_wDc, _wBmp);
        }
        finally { ReleaseDC(IntPtr.Zero, sdc); }
        _wW = gw; _wH = gh;
        int n = gw * gh;
        _wPix = new int[n]; _wPrev = new byte[n]; _wCur = new byte[n]; _wHist = new byte[n];
        _wRing = new ulong[WindowFrames][];
        for (int i = 0; i < WindowFrames; i++) _wRing[i] = new ulong[(n + 63) / 64];
        _wRingPos = 0;
    }

    private void ClearHistory()
    {
        Array.Clear(_wHist);
        foreach (var b in _wRing) Array.Clear(b);
        _wRingPos = 0;
    }

    private void FreeGrid()
    {
        if (_wDc != IntPtr.Zero) { if (_wOld != IntPtr.Zero) SelectObject(_wDc, _wOld); DeleteDC(_wDc); }
        if (_wBmp != IntPtr.Zero) DeleteObject(_wBmp);
        _wDc = _wBmp = _wOld = _wBits = IntPtr.Zero;
        _wW = _wH = 0;
    }

    private void StopBehindWatch()
    {
        var t = _watchTimer; _watchTimer = null;
        if (t != null) { using var done = new ManualResetEvent(false); if (t.Dispose(done)) done.WaitOne(1000); }
        // 定时器停了、手上的那一次也做完了，才释放 GDI 对象
        for (int i = 0; i < 50 && Volatile.Read(ref _wBusy) == 1; i++) Thread.Sleep(10);
        FreeGrid();
    }
}
