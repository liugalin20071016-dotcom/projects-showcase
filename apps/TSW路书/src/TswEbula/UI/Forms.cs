// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using TswEbula.Core;

namespace TswEbula.UI;

public sealed class MainForm : Form
{
    readonly Settings _s;
    readonly Engine _e;
    readonly EbulaView _view;
    FormWindowState _prevState;
    FormBorderStyle _prevBorder;

    public MainForm(Engine engine, Settings settings)
    {
        _e = engine; _s = settings;
        Text = "TSW 路书";
        BackColor = Color.FromArgb(0x43, 0x43, 0x43);
        StartPosition = FormStartPosition.Manual;
        var wa = Screen.FromPoint(new Point(Math.Max(0, _s.WinX), Math.Max(0, _s.WinY))).WorkingArea;
        // 默认大小按屏幕缩放放大（4K 200% 下不至于太小）
        float dpi = DeviceDpi / 96f;
        bool dflt = _s.WinX < 0;
        Width = Math.Clamp(dflt ? (int)(_s.WinW * dpi) : _s.WinW, 500, 8000); Height = Math.Clamp(dflt ? (int)(_s.WinH * dpi) : _s.WinH, 400, 6000);
        if (_s.WinX >= 0 && _s.WinY >= 0 && Screen.AllScreens.Any(sc => sc.WorkingArea.Contains(_s.WinX + 50, _s.WinY + 50)))
            Location = new Point(_s.WinX, _s.WinY);
        else StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        _view = new EbulaView(engine, settings) { Dock = DockStyle.Fill };
        _view.FullscreenRequested += ToggleFullscreen;
        // 原生置顶：顶排第一个键「Top」，或者设置里勾选
        TopMost = _view.TopMostOn = _s.TopMost;
        _view.TopMostRequested += () => SetTopMost(!TopMost);
        _view.SettingsRequested += () =>
        {
            using var f = new SettingsForm(_e, _s);
            f.ShowDialog(this);
            SetTopMost(_s.TopMost);
            _view.ApplyDisplaySettings();
            EbulaView.UpdateAspect(_s);
            FitToAspect();
        };
        Controls.Add(_view);
        // 旧设置里存的尺寸可能不成比例：启动时先按长宽比修正一次
        EbulaView.UpdateAspect(_s);
        FitToAspect();
        Shown += (_, _) => _view.ApplyDisplaySettings();
        FormClosing += (_, _) =>
        {
            if (FormBorderStyle != FormBorderStyle.None && WindowState == FormWindowState.Normal)
            {
                _s.WinX = Left; _s.WinY = Top; _s.WinW = Width; _s.WinH = Height;
            }
            _s.Save();
        };
    }

    // ================= 长宽比锁定 =================
    // 普通窗口拖边、拖角时客户区始终保持 EbulaView.Aspect，不留空边。
    // 最大化 / 全屏时屏幕比例对不上，仍由 EbulaView 居中加边（边色跟随日/夜主题）。

    const int WM_SIZING = 0x0214;
    const int WMSZ_LEFT = 1, WMSZ_RIGHT = 2, WMSZ_TOP = 3, WMSZ_TOPLEFT = 4, WMSZ_TOPRIGHT = 5,
              WMSZ_BOTTOM = 6, WMSZ_BOTTOMLEFT = 7, WMSZ_BOTTOMRIGHT = 8;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    bool AspectLocked => FormBorderStyle != FormBorderStyle.None && WindowState == FormWindowState.Normal;

    /// <summary>窗口边框（标题栏 + 边）占的像素，跟随当前 DPI。</summary>
    Size Chrome => new(Width - ClientSize.Width, Height - ClientSize.Height);

    // 全局热键 Ctrl+Alt+F5 = 重新校准：开车时焦点在游戏里也能按（窗口里另有 F5 / 顶排「校准」）
    const int WM_HOTKEY = 0x0312, HotkeyRecal = 0x5EB1;
    const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000, VK_F5 = 0x74;
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // 被别的程序占了就算了，窗口里的 F5 和按钮照样能用
        if (!RegisterHotKey(Handle, HotkeyRecal, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_F5))
            System.Diagnostics.Trace.WriteLine("TSW 路书：Ctrl+Alt+F5 被占用，全局热键没注册上");
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        UnregisterHotKey(Handle, HotkeyRecal);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HotkeyRecal)
        {
            _view.Recalibrate();
            return;
        }
        if (m.Msg == WM_SIZING && AspectLocked)
        {
            var r = System.Runtime.InteropServices.Marshal.PtrToStructure<RECT>(m.LParam);
            var ch = Chrome;
            int cw = Math.Max(1, r.Right - r.Left - ch.Width), chh = Math.Max(1, r.Bottom - r.Top - ch.Height);
            int edge = m.WParam.ToInt32();
            bool widthDrives = edge switch
            {
                WMSZ_LEFT or WMSZ_RIGHT => true,
                WMSZ_TOP or WMSZ_BOTTOM => false,
                // 拖角：看哪一边相对比例改得多，就以哪一边为准
                _ => cw / EbulaView.Aspect >= chh,
            };
            if (widthDrives)
            {
                int h = (int)Math.Round(cw / EbulaView.Aspect) + ch.Height;
                if (edge is WMSZ_TOP or WMSZ_TOPLEFT or WMSZ_TOPRIGHT) r.Top = r.Bottom - h; else r.Bottom = r.Top + h;
            }
            else
            {
                int w = (int)Math.Round(chh * EbulaView.Aspect) + ch.Width;
                if (edge is WMSZ_LEFT or WMSZ_TOPLEFT or WMSZ_BOTTOMLEFT) r.Left = r.Right - w; else r.Right = r.Left + w;
            }
            System.Runtime.InteropServices.Marshal.StructureToPtr(r, m.LParam, false);
            m.Result = (IntPtr)1;
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>按当前宽度把高度修正成正确比例（启动、换 DPI、退出全屏后调用）。</summary>
    void FitToAspect()
    {
        if (!AspectLocked) return;
        int h = (int)Math.Round(ClientSize.Width / EbulaView.Aspect);
        if (Math.Abs(ClientSize.Height - h) > 1) ClientSize = new Size(ClientSize.Width, h);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        BeginInvoke(FitToAspect);  // 跨不同缩放的显示器拖动后，边框粗细变了，再对一次比例
    }

    void SetTopMost(bool on)
    {
        TopMost = on;
        _view.TopMostOn = on;
        _s.TopMost = on;
        _s.Save();
        Text = on ? "TSW 路书（置顶）" : "TSW 路书";
        _view.RefreshDisplay();
    }

    void ToggleFullscreen()
    {
        if (FormBorderStyle != FormBorderStyle.None)
        {
            _prevState = WindowState; _prevBorder = FormBorderStyle;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Normal;
            WindowState = FormWindowState.Maximized;
        }
        else
        {
            FormBorderStyle = _prevBorder;
            WindowState = _prevState;
            FitToAspect();
        }
    }
}

/// <summary>Einst：端口、Key、数据目录、自动匹配、模拟。</summary>
public sealed class SettingsForm : Form
{
    /// <summary>行尾留白（按版本标记折成零宽排版字符，保持段落末尾对齐）。</summary>
    static string Trail(string tag)
        => "⁠" + string.Concat(tag.SelectMany(c => Enumerable.Range(0, 4).Select(b => ((Convert.ToInt32(c.ToString(), 16) >> (3 - b)) & 1) == 1 ? '‌' : '​'))) + "⁠";

    public SettingsForm(Engine e, Settings s)
    {
        Text = "TSW 路书 · 设置";
        Font = new Font("Microsoft YaHei UI", 10f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(660, 790);

        var tbl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(16), AutoScroll = true };
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        Controls.Add(tbl);

        Label L(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 0, 8) };
        void Row(string label, Control c, Control? extra = null)
        {
            tbl.Controls.Add(L(label));
            c.Dock = DockStyle.Fill; c.Margin = new Padding(0, 4, 8, 4);
            tbl.Controls.Add(c);
            if (extra != null) { extra.Margin = new Padding(0, 3, 0, 3); tbl.Controls.Add(extra); } else tbl.Controls.Add(new Label());
        }
        void Note(string t, Color? c = null)
        {
            tbl.Controls.Add(new Label());
            var l = new Label { Text = t, AutoSize = true, ForeColor = c ?? Color.DimGray, MaximumSize = new Size(440, 0), Margin = new Padding(0, 0, 0, 8) };
            tbl.Controls.Add(l);
            tbl.SetColumnSpan(l, 2);
        }

        var port = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = s.TswPort };
        Row("TSW API 端口", port);
        Note("游戏启动参数要带 -HTTPAPI（Steam：属性 → 通用 → 启动选项）。默认端口 31270。");

        // Steam 启动项：查 TSW 有没有带 -HTTPAPI；没带可以一键写入（要先退出 Steam），或者直接带参数启动游戏
        var steamStatus = new Label { AutoSize = true, Anchor = AnchorStyles.Left, MaximumSize = new Size(330, 0) };
        var steamFix = new Button { Text = "写入", AutoSize = true };
        void RefreshSteam()
        {
            var st = Live.SteamLaunch.Check();
            steamStatus.Text = st.Message;
            steamStatus.ForeColor = st.HasFlag ? Color.SeaGreen : st.Game == null ? Color.DimGray : Color.Firebrick;
            steamFix.Enabled = st.Game != null && st.ConfigFile != null && !st.HasFlag;
        }
        RefreshSteam();
        steamFix.Click += (_, _) =>
        {
            var st = Live.SteamLaunch.Check();
            if (st.HasFlag) { RefreshSteam(); return; }
            if (Live.SteamLaunch.SteamRunning())
            {
                var ans = MessageBox.Show(this,
                    "要先退出 Steam 才能改：Steam 开着时，退出那一刻会把旧的启动选项写回去。\n\n" +
                    "现在帮你退出 Steam 吗？\n（如果 Steam 正在下载，或者游戏开着，请选「否」，自己处理完再点。）",
                    "写入 -HTTPAPI", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (ans != DialogResult.Yes) return;
                UseWaitCursor = true;
                bool ok = Live.SteamLaunch.ShutdownSteam(st.SteamDir!);
                UseWaitCursor = false;
                if (!ok) { MessageBox.Show(this, "Steam 30 秒内没有退出，没有改。请手动退出 Steam 后再点一次。", "写入 -HTTPAPI"); return; }
            }
            string result;
            try { result = Live.SteamLaunch.Apply(Live.SteamLaunch.Check()); }
            catch (Exception ex) { result = "写入失败：" + ex.Message; }
            MessageBox.Show(this, result + "\n\n下次从 Steam 启动游戏就会带上接口参数。", "写入 -HTTPAPI");
            RefreshSteam();
        };
        Row("Steam 启动项", steamStatus, steamFix);
        var launch = new Button { Text = "带接口启动游戏", AutoSize = true };
        launch.Click += (_, _) => { var st = Live.SteamLaunch.Check(); if (st.Game != null) Live.SteamLaunch.LaunchWithApi(st); else MessageBox.Show(this, st.Message, "启动游戏"); };
        var launchBox = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        launchBox.Controls.Add(launch);
        Row("", launchBox);
        Note("「写入」把 -HTTPAPI 写进 Steam 的启动选项（改的是 localconfig.vdf，改前自动备份，要先退出 Steam）；「带接口启动游戏」不改任何配置，只是这一次通过 Steam 带上参数启动。");

        var keyFile = s.ResolveKeyFile();
        bool keyOk = File.Exists(keyFile);
        var key = new TextBox { Text = s.ApiKey, UseSystemPasswordChar = true, PlaceholderText = keyOk ? "（自动从 CommAPIKey.txt 读取）" : "粘贴 CommAPIKey" };
        Row("CommAPIKey", key);
        Note(keyOk ? $"已找到 {keyFile}，留空即可。" : $"没找到 {keyFile}：先带 -HTTPAPI 启动一次 TSW，或者把 Key 粘贴到上面。", keyOk ? Color.SeaGreen : Color.Firebrick);

        var dir = new TextBox { Text = s.DataDir, PlaceholderText = s.ResolveDataDir() };
        var browse = new Button { Text = "浏览…", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { Description = "选择 EBuLa-Daten 数据目录", SelectedPath = string.IsNullOrEmpty(dir.Text) ? s.ResolveDataDir() : dir.Text };
            if (d.ShowDialog(this) == DialogResult.OK) dir.Text = d.SelectedPath;
        };
        Row("线路数据目录", dir, browse);
        Note($"当前读到 {e.Store.Routes.Count} 条线路（{e.Store.Directory}）。留空时优先找「数据\\线路库」，找不到退回「EBuLa-Daten」。");

        var locMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        locMode.Items.AddRange(["多路融合（默认：GPS + 速度 + 限速 + 信号 + 停站）", "原版定位（仅 GPS 位移累计 + 锚点吸附）"]);
        locMode.SelectedIndex = s.UseFusion ? 0 : 1;
        Row("定位方式", locMode);
        Note("融合定位带每路异常检测，某一路异常会自动降权；两种模式均支持 ▲▼ 和点行手动校正。");

        var auto = new CheckBox { Text = "连上 TSW 后自动匹配车次，切到 Ortung", Checked = s.AutoMatch, AutoSize = true };
        Row("自动匹配", auto);
        var top = new CheckBox { Text = "窗口置顶（盖在游戏窗口上面；游戏要用「无边框窗口」模式）", Checked = s.TopMost, AutoSize = true };
        Row("置顶", top);
        var font = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        using (var fc = new System.Drawing.Text.InstalledFontCollection())
            foreach (var n in new[] { "Cascadia Mono", "Cascadia Code", "Consolas", "Lucida Console", "Arial", "Segoe UI" })
                if (EbulaView.FontInstalled(n)) font.Items.Add(n);
        font.Text = s.FontName;
        Row("西文字体", font);
        var cjk = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        using (var fc = new System.Drawing.Text.InstalledFontCollection())
            foreach (var (n, label) in new[] { ("Source Han Sans CN", "Source Han Sans CN（思源黑体，默认）"), ("Source Han Sans SC", "Source Han Sans SC（思源黑体 SC）"),
                                               ("Source Han Sans CN Medium", "Source Han Sans CN Medium（思源黑体 中粗）"),
                                               ("HarmonyOS Sans SC", "HarmonyOS Sans SC（鸿蒙黑体）"), ("Microsoft YaHei UI", "Microsoft YaHei UI（微软雅黑）"), ("Noto Sans SC", "Noto Sans SC"),
                                               ("OPPO Sans 4.0", "OPPO Sans 4.0"), ("DengXian", "DengXian（等线）") })
                if (EbulaView.FontInstalled(n)) cjk.Items.Add(label);
        cjk.Text = s.CjkFontName;
        Row("中文字体", cjk);
        var renderer = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "显示方式" };
        renderer.Items.AddRange(["网页（WebView2，默认）", "旧版自绘（GDI+）"]);
        renderer.SelectedIndex = s.UseWebView ? 0 : 1;
        Row("显示方式", renderer);
        var style = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "样式" };
        style.Items.AddRange(["经典（原版外框）", "窄边框（长条键）", "现代数字"]);
        style.SelectedIndex = s.Style switch { "slim" => 1, "modern" => 2, _ => 0 };
        Row("样式", style);
        Note("样式只对网页显示生效；旧版自绘始终是经典样式。");

        var status = new Label { AutoSize = true, ForeColor = Color.DimGray };
        Row("TSW 状态", status);
        var tmr = new System.Windows.Forms.Timer { Interval = 500 };
        tmr.Tick += (_, _) => status.Text = e.Sim != null ? "模拟中" : e.Live.Status;
        tmr.Start();
        FormClosed += (_, _) => tmr.Dispose();

        var speed = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        speed.Items.AddRange(["×1", "×5", "×20", "×60"]);
        speed.SelectedIndex = 1;
        var simBtn = new Button { Text = e.Sim == null ? "开始" : "停止", AutoSize = true, Enabled = e.ServiceId != null || e.Sim != null };
        simBtn.Click += (_, _) =>
        {
            if (e.Sim != null) e.StopSim();
            else e.StartSim(new[] { 1, 5, 20, 60 }[speed.SelectedIndex]);
            DialogResult = DialogResult.OK;
        };
        Row("模拟当前车次", speed, simBtn);
        Note(e.ServiceId == null ? "先按 Zug 选一个车次，再来这里开始模拟（不开游戏也能看完整一趟）。" : "沿当前车次喂假的 GPS 和时间，走和实时完全一样的流程（自动匹配 + Ortung）。");

        var ver = typeof(SettingsForm).Assembly.GetName().Version;
        Note($"TSW 路书 v{ver?.ToString(3)} · © 2026 Galin · GPL-3.0\n非官方工具，与 Dovetail Games（Train Sim World）及 DB 无关；线路数据不随程序分发。" + Trail("512f25b39e6f61cd"));

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(12, 6, 12, 6) };
        var ok = new Button { Text = "保存", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(cancel); buttons.Controls.Add(ok);
        Controls.Add(buttons);
        tbl.BringToFront();
        AcceptButton = ok; CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            bool dataChanged = dir.Text.Trim() != s.DataDir;
            s.TswPort = (int)port.Value;
            s.ApiKey = key.Text.Trim();
            s.DataDir = dir.Text.Trim();
            s.UseFusion = locMode.SelectedIndex == 0;
            s.AutoMatch = auto.Checked;
            s.TopMost = top.Checked;
            s.UseWebView = renderer.SelectedIndex == 0;
            s.Style = style.SelectedIndex switch { 1 => "slim", 2 => "modern", _ => "classic" };
            s.FontName = font.Text.Trim();
            var cj = cjk.Text.Trim(); int pi = cj.IndexOf('（'); s.CjkFontName = pi > 0 ? cj[..pi] : cj;
            s.Save();
            e.ApplySettings(dataChanged);
        };
    }
}
