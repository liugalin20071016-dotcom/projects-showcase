using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using static ClaudePet.Native;

namespace ClaudePet;

/// <summary>
/// 桌宠窗口：无边框、置顶、不进任务栏、不抢焦点。
/// 画面走 DirectComposition + WebView2 可视化托管（CompositionController），窗口没有重定向位图，按像素透明。
/// 平时整个窗口鼠标穿透（WS_EX_TRANSPARENT）；网页做射线检测，光标落在螃蟹、键盘、鼠标模型上时才关掉穿透，
/// 这时可以摸它、点它、拖着窗口走。
/// </summary>
internal sealed partial class PetForm : Form
{
    private const int BaseW = 480, BaseH = 311; // 和原型 680×440 同比例；100% 时约为原型的七成
    private const string HostName = "claudepet.local";

    private readonly Settings _s = Settings.Load();
    private readonly StateHub _hub = new();
    private StatusServer? _server;
    private InputHooks? _hooks;
    private readonly PasswordWatcher _pw = new();
    private readonly NotifyIcon _tray = new();
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 16 };
    private readonly Random _rng = new();

    private IDCompositionDevice? _dc;
    private IDCompositionTarget? _target;
    private IDCompositionVisual? _visual;
    private CoreWebView2CompositionController? _cc;
    private bool _ready;

    private bool? _caps;           // 上次发给网页的大写锁定状态，null = 还没发过
    private int _hitKind;          // 网页报来的：0 空白 1 螃蟹 2 键盘/鼠标模型
    private bool _clickThrough = true;
    private Point _lastCur = new(int.MinValue, int.MinValue);
    private long _lastHubTick, _lastTopmost;

    private bool _mouseDownHere, _dragging;

#if !FAMILY
    private QuotaMonitor? _quota;      // AI 额度圆环的数据（后台线程读，家用版没有）
    private AntigravityStatus? _agStatus; // Antigravity 对话在不在跑（它没有 hooks，桌宠自己问它本机的接口）
    private QuotaTip? _tip;            // 悬停在圆环上时跟着光标的小窗
    private int _ring = -1;            // 网页报来的：光标下是第几个圆环，-1 没有
    private string? _lastQuota;        // 上次发给网页的额度，没变就不重发
    private long _lastQuotaPush, _lastTip;
    private int _tipRing = -1;         // 小窗当前显示的是哪个圆环
#endif
    private Point _downScreen, _downLoc;

    private static readonly string Mode = Environment.GetEnvironmentVariable("CLAUDEPET_CT") ?? "lt";

    public PetForm()
    {
        Text = "ClaudePet";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.Black;
        Icon = PixelIcon.CreateIcon(32);
        Size = TargetSize(DeviceDpiSafe());
        Location = InitialLocation(Size);

        _hub.WaitingTimeoutMinutes = _s.WaitingTimeoutMinutes;
        _s.Save();   // 让 settings.json 里出现新加的项（比如 WaitingTimeoutMinutes），方便手改

        BuildTray();
        _tick.Tick += (_, _) => OnTick();
        _hub.Changed += (s, cheer) => Ui(() => { OnHubState(s, cheer); Post(StateMsg(s, cheer)); });
    }

    // ---------------- 窗口样式 ----------------

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style = WS_POPUP;
            cp.ExStyle |= WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TRANSPARENT;
            if (Mode == "lt") cp.ExStyle |= WS_EX_LAYERED;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
        base.WndProc(ref m);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { /* 画面全部来自合成树 */ }
    protected override void OnPaint(PaintEventArgs e) { }

    private void SetClickThrough(bool through)
    {
        if (through == _clickThrough || !IsHandleCreated) return;
        _clickThrough = through;
        long ex = (long)GetWindowLongPtr(Handle, GWL_EXSTYLE);
        ex = through ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(Handle, GWL_EXSTYLE, (IntPtr)ex);
    }

    private int DeviceDpiSafe() => IsHandleCreated ? DeviceDpi : (int)(Screen.PrimaryScreen?.Bounds.Width > 0 ? GetSystemDpi() : 96);

    private static int GetSystemDpi()
    {
        using var g = Graphics.FromHwnd(IntPtr.Zero);
        return (int)g.DpiX;
    }

    private Size TargetSize(int dpi)
    {
        double k = _s.Scale * dpi / 96.0;
        return new Size((int)Math.Round(BaseW * k), (int)Math.Round(BaseH * k));
    }

    private Point InitialLocation(Size size)
    {
        if (_s.X is int x && _s.Y is int y)
        {
            var r = new Rectangle(x, y, size.Width, size.Height);
            // 至少要有一块 80×80 落在某个屏幕里，否则当成丢了
            if (Screen.AllScreens.Any(sc => { var i = Rectangle.Intersect(sc.WorkingArea, r); return i.Width >= 80 && i.Height >= 80; }))
                return new Point(x, y);
        }
        var wa = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea;
        return new Point(wa.Right - size.Width - 24, wa.Bottom - size.Height);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        // 换到缩放比例不同的显示器、或者改了系统缩放：按新缩放重算大小（自己算，不用 WinForms 的默认缩放）
        e.Cancel = true;
        var sz = TargetSize(e.DeviceDpiNew);
        Bounds = new Rectangle(e.SuggestedRectangle.Location, sz);
        // 贴着边时：按新的大小重新贴好（换了缩放的显示器、改了系统缩放）
        if (DockSide != "none" && !_dragging) BeginInvoke(() => Relayout(false));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_cc != null) _cc.Bounds = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height);
        try { _dc?.Commit(); } catch { }
    }

    // ---------------- 启动 ----------------

    protected override async void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (Mode == "lt") SetLayeredWindowAttributes(Handle, 0, 255, 0x2 /* LWA_ALPHA */);
        Size = TargetSize(DeviceDpi);
        Location = InitialLocation(Size);
        // 没装 WebView2 运行时（少数 Win10）：用中文说清楚去哪下载，而不是弹一串英文错误
        try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException)
        {
            const string url = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
            if (MessageBox.Show("这台电脑还缺一个微软的小组件「WebView2 运行时」，桌宠要靠它画画面。\n\n点「确定」会打开微软官方的下载页，下载后双击安装，装好再打开桌宠就行。",
                    "Claude 桌宠", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK)
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            ExitApp();
            return;
        }
        try
        {
            _dc = DComp.CreateDevice();
            _dc.CreateTargetForHwnd(Handle, true, out _target);
            _dc.CreateVisual(out _visual);
            _target.SetRoot(_visual);

            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudePet", "WebView2");
            // 窗口带鼠标穿透时 Chromium 可能误判"被遮住"而停止绘制，关掉原生遮挡检测
            var opts = new CoreWebView2EnvironmentOptions("--disable-features=CalculateNativeWinOcclusion");
            var env = await CoreWebView2Environment.CreateAsync(null, data, opts);
            _cc = await env.CreateCoreWebView2CompositionControllerAsync(Handle);
            _cc.RootVisualTarget = _visual;
            _cc.DefaultBackgroundColor = Color.Transparent;
            _cc.Bounds = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height);
            _cc.IsVisible = _s.Visible;

            var core = _cc.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("CLAUDEPET_DEVTOOLS") == "1";
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.SetVirtualHostNameToFolderMapping(HostName, Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.DenyCors);
            core.WebMessageReceived += OnWebMessage;
            core.Navigate($"https://{HostName}/index.html");
            _dc.Commit();
        }
        catch (Exception ex)
        {
            MessageBox.Show("桌宠画面启动失败（WebView2 / DirectComposition）：\n" + ex.Message, "ClaudePet", MessageBoxButtons.OK, MessageBoxIcon.Error);
            ExitApp();
            return;
        }

        _hooks = new InputHooks();
        _hooks.KeyDown += (code, shift) => Ui(() => OnGlobalKey(code, shift));
        _hooks.MouseDown += (b, x, y) => Ui(() => OnGlobalMouseDown(b, new Point(x, y)));
        _hooks.Wheel += (d, x, y) => Ui(() => OnGlobalWheel(d, new Point(x, y)));
        _hooks.FocusChanged += _pw.Poke;
        if (!_hooks.Installed)
            _tray.ShowBalloonTip(5000, "ClaudePet", "全局键鼠监听没装上，它只能看光标，不会跟着打字了。", ToolTipIcon.Warning);

#if !FAMILY
        // 家用版不开状态端口：没有 Claude Code，用不上
        _server = new StatusServer(_hub);
        if (!_server.Start(out var err))
            _tray.ShowBalloonTip(5000, "ClaudePet", $"状态端口 127.0.0.1:{StatusServer.Port} 开不了（{err}），Claude Code 的状态联动用不了。", ToolTipIcon.Warning);
        _quota = new QuotaMonitor(_s.QuotaAPath);
        _quota.Changed += () => Ui(() => PushQuota(false));
        _hub.SessionSettled += _quota.Nudge;   // 有会话干完活 / 空闲了：顺手刷新一次 Claude 额度（QuotaMonitor 里有防抖）
        _agStatus = new AntigravityStatus(_hub);
#endif

        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
        ApplyBehindWatch();
        _tick.Start();
    }

    protected override void SetVisibleCore(bool value)
    {
        // 第一次显示时按设置决定是否隐藏（托盘里还能叫出来）
        if (!IsHandleCreated) { CreateHandle(); }
        base.SetVisibleCore(value && _s.Visible);
    }

    // ---------------- 网页通信 ----------------

    private void Ui(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); } catch { }
    }

    private void Post(object o)
    {
        if (!_ready || _cc == null || !PetShown) return;
        try { _cc.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(o)); } catch { }
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var r = doc.RootElement;
            switch (r.GetProperty("t").GetString())
            {
                case "ready":
                    _ready = true;
                    _caps = null; // 让下一帧把大写锁定的当前状态发过去（不带切换动画）
                    SendConfig();
                    Post(StateMsg(_hub.Current, false));
#if !FAMILY
                    PushQuota(true);
#endif
                    ResendOcclusion();
                    break;
                case "box":
                    OnBox(r.GetProperty("l").GetDouble(), r.GetProperty("top").GetDouble(), r.GetProperty("r").GetDouble(), r.GetProperty("b").GetDouble());
                    break;
#if !FAMILY
                case "ring":
                    _ring = r.GetProperty("i").GetInt32();
                    UpdateTip(true);
                    break;
#endif
                case "hit":
                    _hitKind = r.GetProperty("v").GetInt32();
                    if (!_mouseDownHere) ApplyHit();
                    break;
                case "err":
                    _tray.ShowBalloonTip(5000, "ClaudePet", r.GetProperty("msg").GetString() ?? "出错了", ToolTipIcon.Error);
                    break;
            }
        }
        catch { }
    }

    private void ApplyHit()
    {
        // 淡成幽灵时整个窗口点穿；否则只有光标落在螃蟹、键盘、鼠标模型上才接鼠标
        SetClickThrough(_ghost || _hitKind == 0);
        Cursor = !_ghost && _hitKind == 1 ? Cursors.Hand : Cursors.Default;
    }

#if !FAMILY
    /// <summary>把额度发给网页画圆环；内容没变就不发（每 30 秒也会重算一次，让"过了重置时间视为回满"及时生效）。</summary>
    private void PushQuota(bool force)
    {
        if (_quota == null) return;
        _lastQuotaPush = Environment.TickCount64;
        var p = _quota.Payload();
        var json = JsonSerializer.Serialize(p);
        if (!force && json == _lastQuota) return;
        _lastQuota = json;
        Post(p);
        if (_ring >= 0) UpdateTip(true);
    }

    /// <summary>悬停小窗：光标在圆环上就跟着光标显示，倒计时每秒刷新；拖动、隐藏时收起。</summary>
    private void UpdateTip(bool now)
    {
        if (_quota == null) return;
        bool show = _ring >= 0 && Visible && PetShown && !_ghost && !_dragging && !_mouseDownHere;
        if (!show) { if (_tip is { Visible: true }) _tip.Hide(); return; }
        long t = Environment.TickCount64;
        if (!now && t - _lastTip < 1000) return;
        _lastTip = t;
        _tip ??= new QuotaTip();
        if (!_tip.Visible || _ring != _tipRing) { _tipRing = _ring; _quota.TipOpened(_ring); }   // 刚打开：数据旧了就当场刷新一次
        _tip.ShowAt(_quota.Tip(_ring), Cursor.Position, DeviceDpi);
    }
#endif

#if FAMILY
    private const bool Lite = true;   // 家用版：老电脑上省着点画（最多 30 帧、清晰度略降）
#else
    private const bool Lite = false;
#endif
    private void SendConfig() => Post(new { t = "cfg", sleepMs = _s.SleepSeconds * 1000, hand = _s.Hand, opacity = _s.Opacity, lite = Lite, fps = Math.Max(0, _s.MaxFps)
#if !FAMILY
        , motion = _s.Motion is "smooth" or "balanced" or "saver" ? _s.Motion : "smooth", sharp = _s.Sharp
#endif
    });

    /// <summary>发给网页的状态：自用版带上现在在干活的有哪几家（w），网页按它在头顶并排画星芒 / Codex / Antigravity 小标。</summary>
    private object StateMsg(string s, bool cheer)
#if FAMILY
        => new { t = "state", s, cheer };
#else
        => new { t = "state", s, cheer, w = _hub.Working };
#endif

    // 锁屏 / 切走用户时没人看得见：停掉绘制（Chromium 的遮挡检测关掉了，自己不会停），解锁后恢复
    private bool _locked;
    private void OnSessionSwitch(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        bool lockNow = e.Reason is Microsoft.Win32.SessionSwitchReason.SessionLock or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect;
        bool unlockNow = e.Reason is Microsoft.Win32.SessionSwitchReason.SessionUnlock or Microsoft.Win32.SessionSwitchReason.ConsoleConnect or Microsoft.Win32.SessionSwitchReason.RemoteConnect;
        if (!lockNow && !unlockNow) return;
        Ui(() =>
        {
            _locked = lockNow;
            if (_cc != null) _cc.IsVisible = PetShown && !_locked;
#if !FAMILY
            if (unlockNow) _quota?.Nudge();   // 离开一阵回来：额度多半旧了
#endif
        });
    }

    // ---------------- 全局输入 ----------------

    private void OnGlobalKey(string code, bool shift)
    {
        // 焦点在密码框：换成随机字母键，键帽印"•"。真实按键不会到网页里。
        if (_pw.IsPassword) Post(new { t = "key", c = KeyMap.Letters[_rng.Next(KeyMap.Letters.Length)], m = true });
        else Post(new { t = "key", c = code, m = false, s = shift });
    }

    private void OnGlobalMouseDown(int button, Point pt)
    {
        // 点在桌宠身上的那一下由窗口自己处理（摸、按键、拖动），这里只转发"用户在别处点鼠标"
        if (!_clickThrough && Bounds.Contains(pt)) return;
        if (button == 2) return;
        Post(new { t = "click", b = button });
    }

    private void OnGlobalWheel(int d, Point pt)
    {
        // 光标在桌宠身上时按住 Ctrl 滚轮：缩放大小（每格放大/缩小约 8%，小尺寸时也调得细）
        if (!_clickThrough && Bounds.Contains(pt) && (Control.ModifierKeys & Keys.Control) != 0)
        {
            double next = _s.Scale * Math.Pow(1.08, d);
            if (Math.Abs(Math.Round(next, 2) - _s.Scale) < 0.001) next = _s.Scale + 0.01 * Math.Sign(d);
            ApplyScale(next);
            return;
        }
        Post(new { t = "wheel", d });
    }

    private const double MinScale = 0.15, MaxScale = 1.6;

    /// <summary>改大小：以键盘底边中点为锚点缩放，桌宠不会"跳走"。实际像素 = 基准 × 比例 × 当前显示器缩放。</summary>
    private void ApplyScale(double scale)
    {
        scale = Math.Round(Math.Clamp(scale, MinScale, MaxScale), 2);
        if (Math.Abs(scale - _s.Scale) < 0.001) return;
        var old = Bounds;
        _s.Scale = scale;
        var sz = TargetSize(DeviceDpi);
        int cx = old.Left + old.Width / 2;
        Bounds = new Rectangle(cx - sz.Width / 2, old.Bottom - sz.Height, sz.Width, sz.Height);
        _s.X = Left; _s.Y = Top;
        _s.Save();
        if (DockSide != "none") Relayout(false);
    }

    private void OnTick()
    {
        long now = Environment.TickCount64;
        if (now - _lastHubTick > 1000) { _lastHubTick = now; _hub.Tick(); }
#if !FAMILY
        if (now - _lastQuotaPush > 30_000) PushQuota(false);
        if (_ring >= 0 || _tip is { Visible: true }) UpdateTip(false);
#endif
        if (now - _lastTopmost > 5000 && !_dragging && Visible)
        {
            _lastTopmost = now;
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        FullscreenTick(now);
        if (!_ready || !Visible) { BehindIdle(); return; }
        OcclusionTick(now);
        // 大写锁定：读系统真实的切换状态（不自己数按键次数），变了才通知网页
        bool caps = (GetKeyState(0x14) & 1) != 0;
        if (_caps != caps) { Post(new { t = "caps", on = caps, flip = _caps.HasValue }); _caps = caps; }
        GetCursorPos(out var p);
        var cur = new Point(p.X, p.Y);
        if (cur == _lastCur) return;
        var b = Bounds;
        bool inside = b.Contains(cur);
        // 贴边时整幅画面在窗口里平移过，换算回画面自己的坐标
        Post(new { t = "cur", u = (cur.X - b.Left) / (double)b.Width - _sx, v = (cur.Y - b.Top) / (double)b.Height - _sy, @in = inside });
#if !FAMILY
        if (_ring >= 0) UpdateTip(true);
#endif
        // 光标在桌宠附近移动算"在逗它"，只看光标；离开一段距离才算"在用鼠标"
        var near = Rectangle.Inflate(b, 24, 24);
        if (_lastCur.X != int.MinValue && !near.Contains(cur) && !_dragging)
            Post(new { t = "mm", dx = cur.X - _lastCur.X, dy = cur.Y - _lastCur.Y });
        _lastCur = cur;
    }

    // ---------------- 窗口上的鼠标：摸、点、拖 ----------------

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            _mouseDownHere = true;
            _dragging = false;
            _downScreen = PointToScreen(e.Location); // 按下那一刻的位置（Cursor.Position 是处理消息时的位置，界面线程慢一拍就会偏）
            _downLoc = Location;
            Capture = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_mouseDownHere) return;
        var c = Cursor.Position;
        int dx = c.X - _downScreen.X, dy = c.Y - _downScreen.Y;
        if (!_dragging && Math.Abs(dx) + Math.Abs(dy) > 5)
        {
            _dragging = true; Cursor = Cursors.SizeAll;
#if !FAMILY
            UpdateTip(true);
#endif
        }
        if (_dragging) Location = new Point(_downLoc.X + dx, _downLoc.Y + dy);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _mouseDownHere)
        {
            _mouseDownHere = false;
            Capture = false;
            if (_dragging)
            {
                _dragging = false;
                _s.X = Location.X; _s.Y = Location.Y; _s.Save();
                AfterDrop();
            }
            else Tap(0);
            ApplyHit();
        }
        else if (e.Button == MouseButtons.Right)
        {
            _menu.Show(Cursor.Position);
        }
    }

    private void Tap(int button)
    {
        var c = Cursor.Position; var b = Bounds;
        Post(new { t = "tap", b = button, u = (c.X - b.Left) / (double)b.Width - _sx, v = (c.Y - b.Top) / (double)b.Height - _sy, m = _pw.IsPassword });
    }

    // ---------------- 托盘 ----------------

    private ToolStripMenuItem _miShow = null!, _miAuto = null!, _miSize = null!, _miGhost = null!, _miBehind = null!, _miDock = null!, _miFull = null!;
    private readonly List<(ToolStripMenuItem item, double a)> _miFadeA = new();
    private readonly List<(ToolStripMenuItem item, double sec)> _miFadeT = new();
    private readonly List<(ToolStripMenuItem item, int sec)> _miSleep = new();
    private readonly List<(ToolStripMenuItem item, string hand)> _miHand = new();
    private readonly List<(ToolStripMenuItem item, double scale)> _miScale = new();
    private readonly List<(ToolStripMenuItem item, double opacity)> _miOpacity = new();
    private readonly List<(ToolStripMenuItem item, int fps)> _miFps = new();
#if !FAMILY
    private readonly List<(ToolStripMenuItem item, string mode)> _miMotion = new();
    private ToolStripMenuItem? _miSharp;
#endif

    private void BuildTray()
    {
        _miShow = new ToolStripMenuItem("隐藏桌宠", null, (_, _) => ToggleVisible());
        _menu.Items.Add(_miShow);
        _menu.Items.Add(new ToolStripSeparator());

        var sleep = new ToolStripMenuItem("闲置多久去睡觉");
        foreach (var (label, sec) in new[] { ("10 秒", 10), ("30 秒", 30), ("1 分钟", 60), ("2 分钟", 120), ("5 分钟", 300), ("不睡觉", 0) })
        {
            var mi = new ToolStripMenuItem(label, null, (_, _) => { _s.SleepSeconds = sec; _s.Save(); SendConfig(); });
            sleep.DropDownItems.Add(mi); _miSleep.Add((mi, sec));
        }
        _menu.Items.Add(sleep);

        // 键盘和鼠标都掉过头来朝着螃蟹：右手边 = 螃蟹自己的右手边，在屏幕左侧
        var hand = new ToolStripMenuItem("鼠标在");
        foreach (var (label, h) in new[] { ("螃蟹右手边（屏幕左侧）", "right"), ("螃蟹左手边（屏幕右侧）", "left") })
        {
            var mi = new ToolStripMenuItem(label, null, (_, _) => { _s.Hand = h; _s.Save(); SendConfig(); });
            hand.DropDownItems.Add(mi); _miHand.Add((mi, h));
        }
        _menu.Items.Add(hand);

        _miSize = new ToolStripMenuItem("大小");
        foreach (var k in new[] { 0.15, 0.2, 0.25, 0.3, 0.35, 0.4, 0.5, 0.6, 0.75, 1.0 })
        {
            var mi = new ToolStripMenuItem($"{k * 100:0}%" + (k == Settings.DefaultScale ? "（默认）" : ""), null, (_, _) => ApplyScale(k));
            _miSize.DropDownItems.Add(mi); _miScale.Add((mi, k));
        }
        _miSize.DropDownItems.Add(new ToolStripSeparator());
        _miSize.DropDownItems.Add(new ToolStripMenuItem("光标放在桌宠上按住 Ctrl 滚滚轮可以微调（15%～160%）") { Enabled = false });
        _menu.Items.Add(_miSize);

        var opac = new ToolStripMenuItem("透明度");
        foreach (var k in new[] { 1.0, 0.9, 0.8, 0.7, 0.6, 0.5, 0.4 })
        {
            var mi = new ToolStripMenuItem(k == 1.0 ? "不透明（默认）" : $"{k * 100:0}%", null, (_, _) => { _s.Opacity = k; _s.Save(); SendConfig(); });
            opac.DropDownItems.Add(mi); _miOpacity.Add((mi, k));
        }
        _menu.Items.Add(opac);

        // 减少遮挡：三个开关，默认都开
        _menu.Items.Add(new ToolStripSeparator());
        _miGhost = new ToolStripMenuItem("靠近就变透明（按住 Ctrl 才能摸）", null, (_, _) => { _s.GhostNear = !_s.GhostNear; _s.Save(); });
        _miDock = new ToolStripMenuItem("拖到屏幕边上自动贴边", null, (_, _) => SetEdgeDock(!_s.EdgeDock));
        _miFull = new ToolStripMenuItem("全屏时自动隐藏", null, (_, _) => { _s.HideFullscreen = !_s.HideFullscreen; _s.Save(); });
        _miBehind = new ToolStripMenuItem("身后画面变化时变透明（开着时截图、录屏、共享屏幕里看不到桌宠）", null, (_, _) => { _s.FadeOnChange = !_s.FadeOnChange; _s.Save(); ApplyBehindWatch(); });
        _menu.Items.Add(_miGhost);
        _menu.Items.Add(_miBehind);
        // 两种「变透明」共用的深浅，和身后静止多久恢复
        var fadeA = new ToolStripMenuItem("变透明时淡到");
        foreach (var k in new[] { 0.15, 0.3, 0.45, 0.6 })
        {
            var mi = new ToolStripMenuItem($"{k * 100:0}%" + (k == 0.3 ? "（默认）" : ""), null, (_, _) => { _s.FadeOpacity = k; _s.Save(); Post(new { t = "ghost", on = _ghost, a = FadeAlpha }); });
            fadeA.DropDownItems.Add(mi); _miFadeA.Add((mi, k));
        }
        _menu.Items.Add(fadeA);
        var fadeT = new ToolStripMenuItem("身后静止多久恢复");
        foreach (var k in new[] { 1.5, 3.0, 5.0, 8.0 })
        {
            var mi = new ToolStripMenuItem($"{k:0.#} 秒" + (k == 3.0 ? "（默认）" : ""), null, (_, _) => { _s.FadeStillSeconds = k; _s.Save(); });
            fadeT.DropDownItems.Add(mi); _miFadeT.Add((mi, k));
        }
        _menu.Items.Add(fadeT);
        _menu.Items.Add(_miDock);
        _menu.Items.Add(_miFull);
        _menu.Items.Add(new ToolStripSeparator());

#if !FAMILY
        // 帧率上限：动起来时最多画多少帧；没动静时自动降到 30 帧、睡着 20 帧（不管这里怎么选）
        var fps = new ToolStripMenuItem("帧率上限");
        foreach (var (label, f) in new[] { ("30 帧（最省电）", 30), ("60 帧（默认）", 60), ("不限（跟屏幕刷新率，最费电）", 0) })
        {
            var mi = new ToolStripMenuItem(label, null, (_, _) => { _s.MaxFps = f; _s.Save(); SendConfig(); });
            fps.DropDownItems.Add(mi); _miFps.Add((mi, f));
        }
        _menu.Items.Add(fps);
        // 动画：流畅和省电之间取舍（12-12 Galin 嫌卡，默认流畅）
        var motion = new ToolStripMenuItem("动画");
        foreach (var (label, m) in new[] { ("流畅（默认）", "smooth"), ("均衡：没动静时降到 30 帧", "balanced"), ("省电：最多 30 帧", "saver") })
        {
            var mi = new ToolStripMenuItem(label, null, (_, _) => { _s.Motion = m; _s.Save(); SendConfig(); });
            motion.DropDownItems.Add(mi); _miMotion.Add((mi, m));
        }
        _menu.Items.Add(motion);
        _miSharp = new ToolStripMenuItem("高清画面（超采样，更锐利）", null, (_, _) => { _s.Sharp = !_s.Sharp; _s.Save(); SendConfig(); });
        _menu.Items.Add(_miSharp);

        var test = new ToolStripMenuItem("试一下状态");
        // 试用会话按家分开记（claude:/codex:/ag: 托盘试用），可以叠着点：先点 Codex 再点 Claude 就是两家一起在干
        string[] tk = { "claude:托盘试用", "codex:托盘试用", "ag:托盘试用" };
        void TryState(int i, string s) { _hub.Report(tk[i], s, "托盘试用"); }
        void TryClear() { foreach (var k in tk) _hub.Report(k, "idle"); }
        test.DropDownItems.Add(new ToolStripMenuItem("Claude 在干活（星芒）", null, (_, _) => TryState(0, "working")));
        test.DropDownItems.Add(new ToolStripMenuItem("Codex 在干活", null, (_, _) => TryState(1, "working")));
        test.DropDownItems.Add(new ToolStripMenuItem("Antigravity 在干活", null, (_, _) => TryState(2, "working")));
        test.DropDownItems.Add(new ToolStripMenuItem("三家一起干活", null, (_, _) => { for (int i = 0; i < 3; i++) TryState(i, "working"); }));
        test.DropDownItems.Add(new ToolStripSeparator());
        test.DropDownItems.Add(new ToolStripMenuItem("等你批准", null, (_, _) => TryState(0, "waiting")));
        test.DropDownItems.Add(new ToolStripMenuItem("干完活了", null, (_, _) => { TryState(1, "idle"); TryState(2, "idle"); TryState(0, "done"); }));
        test.DropDownItems.Add(new ToolStripMenuItem("空闲", null, (_, _) => TryClear()));
        // 12-13 第二版：小标只剩一种画法（Codex「>_」、Antigravity 用 Gemini 四角星），「小标样式」菜单和 Badge 设置都删了；旧设置文件里的 Badge 读到也直接忽略
        _menu.Items.Add(test);
        _menu.Items.Add(new ToolStripMenuItem("立刻刷新 AI 额度", null, (_, _) => _quota?.RefreshNow()));
#endif

        _menu.Items.Add(new ToolStripMenuItem("位置复位", null, (_, _) => ResetPosition()));
        _miAuto = new ToolStripMenuItem("开机自启", null, (_, _) =>
        {
            try { AutoStart.Enabled = !AutoStart.Enabled; }
            catch (Exception ex) { MessageBox.Show("改不了开机自启：" + ex.Message, "ClaudePet"); }
        });
        _menu.Items.Add(_miAuto);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("退出", null, (_, _) => ExitApp()));

        _menu.Opening += (_, _) =>
        {
            _miShow.Text = _s.Visible ? "隐藏桌宠" : "显示桌宠";
#if !FAMILY
            _ring = -1; UpdateTip(true);
#endif
            foreach (var (mi, sec) in _miSleep) mi.Checked = _s.SleepSeconds == sec;
            foreach (var (mi, h) in _miHand) mi.Checked = _s.Hand == h;
            foreach (var (mi, k) in _miScale) mi.Checked = Math.Abs(_s.Scale - k) < 0.01;
            foreach (var (mi, k) in _miOpacity) mi.Checked = Math.Abs(_s.Opacity - k) < 0.01;
            foreach (var (mi, f) in _miFps) mi.Checked = _s.MaxFps == f;
#if !FAMILY
            foreach (var (mi, m) in _miMotion) mi.Checked = _s.Motion == m;
            if (_miSharp != null) _miSharp.Checked = _s.Sharp;
#endif
            _miSize.Text = $"大小（现在 {_s.Scale * 100:0}%，跟随系统缩放 {DeviceDpi * 100 / 96}%）";
            bool auto = false; try { auto = AutoStart.Enabled; } catch { }
            _miAuto.Checked = auto;
            _miGhost.Checked = _s.GhostNear;
            _miBehind.Checked = _s.FadeOnChange;
            foreach (var (mi, k) in _miFadeA) mi.Checked = Math.Abs(_s.FadeOpacity - k) < 0.01;
            foreach (var (mi, k) in _miFadeT) mi.Checked = Math.Abs(_s.FadeStillSeconds - k) < 0.01;
            _miDock.Checked = _s.EdgeDock;
            _miFull.Checked = _s.HideFullscreen;
        };
        _menu.Opened += (_, _) => _menuOpen = true;
        _menu.Closed += (_, _) => _menuOpen = false;

        _tray.Icon = PixelIcon.CreateIcon(SystemInformation.SmallIconSize.Width >= 32 ? 32 : 16);
        _tray.Text = "ClaudePet 桌宠";
        _tray.ContextMenuStrip = _menu;
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleVisible(); };
        _tray.Visible = true;
    }

    private void ToggleVisible()
    {
        _s.Visible = !_s.Visible;
        _s.Save();
        ApplyShown();
    }

    /// <summary>真正显示与否 = 用户没隐藏它 且 没有因为全屏而自动藏起来。</summary>
    private bool PetShown => _s.Visible && !_fsHidden;

    private void ApplyShown()
    {
        if (_cc != null) _cc.IsVisible = PetShown && !_locked;
        if (PetShown == Visible) return;
        if (PetShown)
        {
            base.SetVisibleCore(true);
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            _lastCur = new Point(int.MinValue, int.MinValue);
            SendConfig();
            Post(StateMsg(_hub.Current, false));
#if !FAMILY
            PushQuota(true);
#endif
            ResendOcclusion();
        }
        else
        {
            base.SetVisibleCore(false);
#if !FAMILY
            _ring = -1; UpdateTip(true);
#endif
        }
    }

    private bool _exiting;
    private void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _tick.Stop();
        StopBehindWatch();
        Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
        _hooks?.Dispose();
        _server?.Dispose();
#if !FAMILY
        _agStatus?.Dispose();
        _quota?.Dispose();
        _tip?.Dispose();
#endif
        _pw.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        Application.Exit();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ExitApp();
        base.OnFormClosed(e);
    }
}
