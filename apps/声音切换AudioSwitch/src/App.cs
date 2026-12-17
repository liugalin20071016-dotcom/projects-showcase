using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AudioSwitch.Audio;
using AudioSwitch.UI;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace AudioSwitch;

sealed class App
{
    const string ShowSignal = @"Local\AudioSwitch.Show", QuitSignal = @"Local\AudioSwitch.Quit";
    const int HkPanel = 1, HkNextOutput = 2, HkNextInput = 3;

    public Settings Settings = null!;
    public Theme Theme = null!;
    public AudioDevices Devices = null!;

    Application _wpf = null!;
    Dispatcher _ui = null!;
    Flyout _flyout = null!;
    Osd _osd = null!;
    OutputWatch _watch = null!;
    Tray _tray = null!;
    MessageWindow _msg = null!;
    DispatcherTimer _refresh = null!;
    readonly List<int> _hotkeys = new();
    readonly List<string> _hotkeyFailed = new();

    static string Exe => Process.GetCurrentProcess().MainModule!.FileName;

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--dump") return Dump(args[1]);
        if (args.Length >= 2 && args[0] == "--preview") return Preview(args[1]);
        if (args.Length >= 2 && args[0] == "--test-resize") return TestResize(args[1]);
        if (args.Length >= 2 && args[0] == "--sessions") return DumpSessions(args[1]);
        if (args.Length >= 3 && args[0] == "--stragglers") return DumpStragglers(args[1], args[2]);
        if (args.Length >= 2 && args[0] == "--set") return SetFromCommandLine(args[1], args.Length >= 3 ? args[2] : "all");
        bool quit = args.Contains("--quit");

        using var mutex = new Mutex(true, @"Local\AudioSwitch.Instance", out bool first);
        if (!first)
        {
            // 已经在运行：让它弹出面板（或退出），自己走人
            AllowSetForegroundWindow(-1);
            Signal(quit ? QuitSignal : ShowSignal);
            return 0;
        }
        if (quit) return 0;

        try { new App().Run(showPanel: !args.Contains("--tray")); }
        catch (Exception e) { Log.Write("崩溃：" + e); throw; }
        return 0;
    }

    void Run(bool showPanel)
    {
        _wpf = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        _ui = Dispatcher.CurrentDispatcher;
        _wpf.DispatcherUnhandledException += (s, e) => { Log.Write("异常：" + e.Exception); e.Handled = true; };

        Settings = Settings.Load();
        Theme = Theme.Current();
        Devices = new AudioDevices();
        Native.SetMenuTheme(Theme.Dark);

        _flyout = new Flyout(this);
        _osd = new Osd(this);
        _watch = new OutputWatch(Devices, _ui, (glyph, title, sub) => _osd.Flash(glyph, title, sub, warn: true));
        _msg = new MessageWindow();
        _msg.Hotkey += OnHotkey;
        _msg.ThemeMaybeChanged += OnThemeMaybeChanged;

        _tray = new Tray();
        _tray.SetIcon(Theme.Dark);
        _tray.LeftClick += () => _flyout.Toggle(fromTray: true);
        _tray.RightClick += ShowTrayMenu;
        UpdateTooltip();
        _tray.Show();
        PinTrayIcon();

        RegisterHotkeys();

        // 设备通知来自后台线程，而且插拔一次会连发好几条：合并成一次刷新
        _refresh = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (s, e) =>
        {
            _refresh.Stop();
            UpdateTooltip();
            if (_flyout.IsVisible) _flyout.Refresh();
        }, _ui);
        _refresh.Stop();
        Devices.Changed += () => _ui.BeginInvoke(new Action(() => { _refresh.Stop(); _refresh.Start(); }));

        ListenForSignals();
        // 手动双击启动：提示一下它在托盘里（开机自启 --tray 时不打扰）
        if (showPanel)
            _ui.BeginInvoke(new Action(() => _osd.Flash(Icons.Headset, "声音切换已在托盘运行",
                Settings.HotkeysEnabled ? $"点托盘图标或按 {Settings.HotkeyPanel} 打开" : "点托盘图标打开")), DispatcherPriority.ApplicationIdle);
        Log.Write("启动 · 快捷键 " + (_hotkeyFailed.Count == 0 ? "正常" : "被占用：" + string.Join("、", _hotkeyFailed)));

        _wpf.Run();

        foreach (int id in _hotkeys) Native.UnregisterHotKey(_msg.Handle, id);
        _tray.Dispose();
        _msg.Dispose();
        Devices.Dispose();
        Log.Write("退出");
    }

    void Quit() => _wpf.Shutdown();

    /// <summary>让托盘图标直接显示在任务栏上，不用手动从「^」里拖出来。资源管理器建记录要一点时间，每 2 秒试一次，最多 30 秒。</summary>
    void PinTrayIcon()
    {
        int tries = 0;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        t.Tick += (s, e) =>
        {
            bool done;
            try { done = TrayPin.EnsureShown(Exe); }
            catch (Exception ex) { Log.Write("设置托盘图标显示失败：" + ex.Message); done = true; }
            if (done || ++tries >= 15) t.Stop();
        };
        t.Start();
    }

    // ---- 切换 ----

    public void SetDefault(AudioDevice d, bool showOsd)
    {
        try
        {
            Devices.SetDefault(d.Id, Settings.AlsoCommunications);
            Log.Write($"切换{(d.IsInput ? "输入" : "输出")} → {d.FullName}");
            if (!d.IsInput) _watch.AfterOwnSwitch(d);
            if (showOsd) _osd.Flash(Icons.For(d.Kind), d.Name, Join(d.IsInput ? "输入" : "输出", d.Adapter));
        }
        catch (Exception e)
        {
            Log.Write($"切换失败 {d.FullName}：{e.Message}");
            _osd.Flash(Icons.Settings, "没能切换到 " + d.Name, e.Message);
        }
        UpdateTooltip();
    }

    public void SetCommunications(AudioDevice d)
    {
        try { Devices.SetCommunications(d.Id); Log.Write("通话默认 → " + d.FullName); }
        catch (Exception e) { Log.Write("设置通话默认失败：" + e.Message); }
    }

    public void SetHidden(string id, bool hidden)
    {
        Settings.Hidden.Remove(id);
        if (hidden) Settings.Hidden.Add(id);
        Settings.Save();
    }

    /// <summary>快捷键：切到下一个设备（跳过隐藏的），并弹提示条。</summary>
    void Next(bool input)
    {
        var list = SafeList(input).Where(d => d.IsDefault || !Settings.Hidden.Contains(d.Id)).ToList();
        if (list.Count == 0)
        {
            _osd.Flash(input ? Icons.MicOff : Icons.Mute, input ? "没有可用的输入设备" : "没有可用的输出设备", "");
            return;
        }
        int i = list.FindIndex(d => d.IsDefault);
        var next = list[(i + 1) % list.Count];
        if (list.Count == 1)
            _osd.Flash(Icons.For(next.Kind), next.Name, Join(input ? "只有这一个输入设备" : "只有这一个输出设备", next.Adapter));
        else
            SetDefault(next, showOsd: true);
        if (_flyout.IsVisible) _flyout.Refresh();
    }

    List<AudioDevice> SafeList(bool input)
    {
        try { return Devices.List(input); }
        catch (Exception e) { Log.Write("枚举设备失败：" + e.Message); return new(); }
    }

    void UpdateTooltip()
    {
        string Cur(bool input) => SafeList(input).FirstOrDefault(d => d.IsDefault)?.Name ?? "无";
        _tray.SetTooltip($"输出：{Cur(false)}\n输入：{Cur(true)}");
    }

    static string Join(string a, string b) => b.Length == 0 ? a : a + " · " + b;

    // ---- 托盘右键菜单 ----

    const int CmdOutput = 100, CmdInput = 200, CmdSettings = 301, CmdMixer = 302, CmdClassic = 303,
              CmdAutoStart = 401, CmdAlsoComm = 402, CmdHotkeys = 403, CmdUnhideAll = 404, CmdFolder = 405, CmdQuit = 500;

    void ShowTrayMenu()
    {
        _flyout.HideFlyout();
        var outs = SafeList(false).Where(d => d.IsDefault || !Settings.Hidden.Contains(d.Id)).ToList();
        var ins = SafeList(true).Where(d => d.IsDefault || !Settings.Hidden.Contains(d.Id)).ToList();

        using var m = new NativeMenu();
        m.Header("输出");
        for (int i = 0; i < outs.Count; i++) m.Item(CmdOutput + i, outs[i].FullName, check: outs[i].IsDefault, radio: true);
        m.Separator();
        m.Header("输入");
        for (int i = 0; i < ins.Count; i++) m.Item(CmdInput + i, ins[i].FullName, check: ins[i].IsDefault, radio: true);
        m.Separator();
        m.Item(CmdSettings, "声音设置");
        m.Item(CmdMixer, "音量合成器");
        m.Item(CmdClassic, "经典声音控制面板");
        m.Separator();
        var opt = m.Sub("选项");
        opt.Item(CmdAutoStart, "开机时自动启动", check: AutoStart.IsOn(Exe));
        opt.Item(CmdAlsoComm, "切换时同时设为通话默认设备", check: Settings.AlsoCommunications);
        opt.Item(CmdHotkeys, "启用快捷键", check: Settings.HotkeysEnabled);
        if (Settings.Hidden.Count > 0) opt.Item(CmdUnhideAll, $"取消隐藏全部设备（{Settings.Hidden.Count} 个）");
        opt.Separator();
        opt.Header($"{Settings.HotkeyPanel}　打开面板");
        opt.Header($"{Settings.HotkeyNextOutput}　下一个输出设备");
        opt.Header($"{Settings.HotkeyNextInput}　下一个输入设备");
        if (_hotkeyFailed.Count > 0) opt.Header("被其他程序占用：" + string.Join("、", _hotkeyFailed));
        opt.Separator();
        opt.Item(CmdFolder, "打开设置文件夹");
        m.Item(CmdQuit, "退出");

        Native.GetCursorPos(out var p);
        int cmd = m.Show(_msg.Handle, p.X, p.Y);

        if (cmd >= CmdOutput && cmd < CmdOutput + outs.Count) SetDefault(outs[cmd - CmdOutput], showOsd: false);
        else if (cmd >= CmdInput && cmd < CmdInput + ins.Count) SetDefault(ins[cmd - CmdInput], showOsd: false);
        else switch (cmd)
        {
            case CmdSettings: Open("ms-settings:sound"); break;
            case CmdMixer: Open("ms-settings:apps-volume"); break;
            case CmdClassic: Open("control.exe", "mmsys.cpl"); break;
            case CmdAutoStart:
                try { AutoStart.Set(Exe, !AutoStart.IsOn(Exe)); } catch (Exception e) { Log.Write("开机自启设置失败：" + e.Message); }
                break;
            case CmdAlsoComm: Settings.AlsoCommunications = !Settings.AlsoCommunications; Settings.Save(); break;
            case CmdHotkeys: Settings.HotkeysEnabled = !Settings.HotkeysEnabled; Settings.Save(); RegisterHotkeys(); break;
            case CmdUnhideAll: Settings.Hidden.Clear(); Settings.Save(); break;
            case CmdFolder: Directory.CreateDirectory(Settings.Dir); Open(Settings.Dir); break;
            case CmdQuit: Quit(); break;
        }
    }

    public static void Open(string target, string? args = null)
    {
        try { Process.Start(new ProcessStartInfo(target) { Arguments = args ?? "", UseShellExecute = true }); }
        catch (Exception e) { Log.Write($"打不开 {target}：{e.Message}"); }
    }

    // ---- 快捷键 ----

    void RegisterHotkeys()
    {
        foreach (int id in _hotkeys) Native.UnregisterHotKey(_msg.Handle, id);
        _hotkeys.Clear();
        _hotkeyFailed.Clear();
        if (!Settings.HotkeysEnabled) return;
        Register(HkPanel, Settings.HotkeyPanel);
        Register(HkNextOutput, Settings.HotkeyNextOutput);
        Register(HkNextInput, Settings.HotkeyNextInput);
    }

    void Register(int id, string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return;
        if (!TryParseHotkey(spec, out int mods, out int vk)) { _hotkeyFailed.Add(spec + "（格式不对）"); return; }
        if (Native.RegisterHotKey(_msg.Handle, id, mods | Native.MOD_NOREPEAT, vk)) _hotkeys.Add(id);
        else _hotkeyFailed.Add(spec);
    }

    /// <summary>"Win+Alt+V" → 修饰键 + 虚拟键码。键名用 WinForms 的 Keys 枚举（A–Z、F1–F24、D0–D9、Oemcomma…）。</summary>
    static bool TryParseHotkey(string spec, out int mods, out int vk)
    {
        mods = 0; vk = 0;
        foreach (var raw in spec.Split('+'))
        {
            var part = raw.Trim();
            switch (part.ToLowerInvariant())
            {
                case "win": mods |= Native.MOD_WIN; break;
                case "alt": mods |= Native.MOD_ALT; break;
                case "ctrl": case "control": mods |= Native.MOD_CONTROL; break;
                case "shift": mods |= Native.MOD_SHIFT; break;
                default:
                    if (part.Length == 1 && char.IsDigit(part[0])) part = "D" + part;
                    if (!Enum.TryParse(part, true, out System.Windows.Forms.Keys k)) return false;
                    vk = (int)k;
                    break;
            }
        }
        return vk != 0 && mods != 0;
    }

    void OnHotkey(int id)
    {
        switch (id)
        {
            case HkPanel: _flyout.Toggle(fromTray: false); break;
            case HkNextOutput: Next(false); break;
            case HkNextInput: Next(true); break;
        }
    }

    // ---- 主题 ----

    void OnThemeMaybeChanged()
    {
        var t = Theme.Current();
        if (t.SameAs(Theme)) return;
        Theme = t;
        Native.SetMenuTheme(t.Dark);
        _tray.SetIcon(t.Dark);
        _flyout.OnThemeChanged();
        _osd.OnThemeChanged();
    }

    // ---- 单实例信号 ----

    void ListenForSignals()
    {
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignal);
        var quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitSignal);
        new Thread(() =>
        {
            while (true)
            {
                if (WaitHandle.WaitAny(new WaitHandle[] { show, quit }) == 1) { _ui.BeginInvoke(new Action(Quit)); return; }
                _ui.BeginInvoke(new Action(() => _flyout.ShowFlyout(fromTray: false)));
            }
        }) { IsBackground = true, Name = "signals" }.Start();
    }

    static void Signal(string name)
    {
        try { using var h = EventWaitHandle.OpenExisting(name); h.Set(); } catch { }
    }

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);

    // ---- 自检 ----

    static int Dump(string path)
    {
        var sb = new StringBuilder();
        using var devs = new AudioDevices();
        foreach (bool input in new[] { false, true })
        {
            sb.AppendLine(input ? "[输入]" : "[输出]");
            foreach (var d in devs.List(input))
            {
                var v = devs.GetVolume(d.Id);
                sb.AppendLine($"{(d.IsDefault ? "*" : " ")}{(d.IsDefaultComm ? "c" : " ")} {d.Name} | {d.Adapter} | {d.Kind} | vol={(v is { } x ? $"{x.level:0.00}{(x.muted ? " muted" : "")}" : "?")} | {d.Id}");
            }
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return 0;
    }

    /// <summary>命令行切换（给脚本、快捷方式用）：--set 设备ID或名字 [all|default|comm]。名字匹配「扬声器 (Realtek(R) Audio)」这种全名或其中一段。</summary>
    static int SetFromCommandLine(string target, string roles)
    {
        using var devs = new AudioDevices();
        var all = devs.List(false).Concat(devs.List(true)).ToList();
        var d = all.FirstOrDefault(x => string.Equals(x.Id, target, StringComparison.OrdinalIgnoreCase))
             ?? all.FirstOrDefault(x => string.Equals(x.FullName, target, StringComparison.CurrentCultureIgnoreCase))
             ?? all.FirstOrDefault(x => x.FullName.IndexOf(target, StringComparison.CurrentCultureIgnoreCase) >= 0);
        if (d == null) return 2;
        try
        {
            if (roles == "comm") devs.SetCommunications(d.Id);
            else devs.SetDefault(d.Id, alsoComm: roles != "default");
            return 0;
        }
        catch (Exception e) { Log.Write("命令行切换失败：" + e.Message); return 1; }
    }

    /// <summary>列出每个设备上挂着哪些程序（采样 1 秒电平，看谁真的在出声）。</summary>
    static int DumpSessions(string path)
    {
        using var devs = new AudioDevices();
        var sb = new StringBuilder();
        string? def = devs.DefaultId(EDataFlow.Render, ERole.Multimedia);
        // 电平是瞬时值：采 5 次取最大
        var peaks = new Dictionary<string, float>();
        List<AudioSession> last = new();
        for (int i = 0; i < 5; i++)
        {
            last = devs.Sessions(false);
            foreach (var s in last) { string k = s.DeviceId + "|" + s.Pid; peaks[k] = Math.Max(peaks.TryGetValue(k, out var p) ? p : 0, s.Peak); }
            Thread.Sleep(200);
        }
        foreach (var g in last.GroupBy(s => s.DeviceId))
        {
            sb.AppendLine($"[{(g.Key == def ? "默认 " : "")}{g.First().DeviceName}]");
            foreach (var s in g)
                sb.AppendLine($"  {s.App,-24} pid={s.Pid,-6} {s.State,-8} peak={peaks[s.DeviceId + "|" + s.Pid]:0.000}{(s.IsSystemSounds ? " (系统声音)" : "")}");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return 0;
    }

    /// <summary>
    /// 自检：假设 assumedDefault 是默认输出，按切换后的同一套规则找「还在别的设备出声的程序」。
    /// 不改任何设置；传一个当前不是默认的设备 ID，就能看到正在播放的程序被认出来。
    /// </summary>
    static int DumpStragglers(string assumedDefault, string path)
    {
        using var devs = new AudioDevices();
        uint self = (uint)Process.GetCurrentProcess().Id;
        var best = new Dictionary<(string, uint), AudioSession>();
        for (int i = 0; i < 4; i++)
        {
            foreach (var s in OutputWatch.Stragglers(devs, assumedDefault, self))
                if (!best.TryGetValue((s.DeviceId, s.Pid), out var o) || s.Peak > o.Peak) best[(s.DeviceId, s.Pid)] = s;
            Thread.Sleep(150);
        }
        var lines = best.Values.Select(s => $"{(s.Peak > 0.02f ? "会提示" : "不提示")}  {s.App} @ {s.DeviceName}  peak={s.Peak:0.000}").ToList();
        if (lines.Count == 0) lines.Add("（没有程序在其他设备上活动）");
        File.WriteAllLines(path, lines, new UTF8Encoding(false));
        return 0;
    }

    /// <summary>面板内容变多变少时，贴任务栏的那条边是否不动。用全新的内存设置，不读不写用户的 settings.json。</summary>
    static int TestResize(string path)
    {
        var app = new App { Settings = new Settings(), Theme = Theme.Current(), Devices = new AudioDevices() };
        var lines = new Flyout(app).SelfTestResize();
        File.WriteAllLines(path, lines, new UTF8Encoding(false));
        app.Devices.Dispose();
        return 0;
    }

    /// <summary>把面板和提示条按浅色/深色各渲染一张 PNG（不弹窗），用来检查排版。</summary>
    static int Preview(string dir)
    {
        Directory.CreateDirectory(dir);
        // 托盘图标走一遍 HICON 往返，和真正放进托盘的是同一张
        int traySize = System.Windows.Forms.SystemInformation.SmallIconSize.Width;
        using (var f = new System.Drawing.Font("Segoe Fluent Icons", traySize, System.Drawing.GraphicsUnit.Pixel))
            File.WriteAllText(Path.Combine(dir, "tray.txt"), $"size={traySize} font={f.Name}");
        foreach (bool dark in new[] { false, true })
        {
            using var bmp = Tray.Render(dark, traySize);
            using var icon = System.Drawing.Icon.FromHandle(bmp.GetHicon());
            using var back = icon.ToBitmap();
            back.Save(Path.Combine(dir, dark ? "tray-dark.png" : "tray-light.png"));
        }
        foreach (bool dark in new[] { false, true })
        {
            var app = new App { Settings = Settings.Load(), Theme = Theme.Current(dark), Devices = new AudioDevices() };
            var fly = new Flyout(app);
            Save(fly.PreviewRoot(), 344, Path.Combine(dir, dark ? "flyout-dark.png" : "flyout-light.png"), dark);
            var osd = new Osd(app);
            Save(osd.PreviewRoot(Icons.Headphones, "耳机", "输出 · Realtek(R) Audio"), double.PositiveInfinity, Path.Combine(dir, dark ? "osd-dark.png" : "osd-light.png"), dark);
            var warn = new Osd(app);
            Save(warn.PreviewRoot(OutputWatch.WarnGlyph, "抖音 还在扬声器出声", "它不跟随系统切换，暂停再播放或重开它即可", warn: true), double.PositiveInfinity, Path.Combine(dir, dark ? "osd-warn-dark.png" : "osd-warn-light.png"), dark);
            var gone = new Osd(app);
            Save(gone.PreviewRoot(OutputWatch.WarnGlyph, "耳机 已断开", "声音改由 扬声器 (Realtek(R) Audio) 播放", warn: true), double.PositiveInfinity, Path.Combine(dir, dark ? "osd-gone-dark.png" : "osd-gone-light.png"), dark);
            app.Devices.Dispose();
        }
        return 0;
    }

    static void Save(FrameworkElement e, double width, string path, bool dark)
    {
        e.Measure(new Size(width, double.PositiveInfinity));
        var size = new Size(double.IsInfinity(width) ? e.DesiredSize.Width : width, e.DesiredSize.Height);
        e.Arrange(new Rect(size));
        e.UpdateLayout();
        const double scale = 2;
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(dark ? Color.FromRgb(0x10, 0x10, 0x10) : Color.FromRgb(0xC8, 0xD4, 0xE0)), null, new Rect(size));
            dc.DrawRectangle(new VisualBrush(e), null, new Rect(size));
        }
        var rtb = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(bg);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
