using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using AudioSwitch.Audio;

namespace AudioSwitch.UI;

/// <summary>托盘左键弹出的面板：上面输出、下面输入，点一下就切；每组带音量和静音。</summary>
sealed class Flyout : Window
{
    sealed class Section
    {
        public bool Input;
        public Button Mute = null!;
        public TextBlock MuteGlyph = null!;
        public Slider Slider = null!;
        public TextBlock Value = null!;
        public StackPanel List = null!;
        public string? DefaultId;
        public bool Muted;
        public Button? SelectedRow;
    }

    readonly App _app;
    readonly Section _out, _in;
    readonly StackPanel _content;
    readonly Border _root;
    readonly TranslateTransform _slide = new();
    readonly DispatcherTimer _poll;
    IntPtr _hwnd, _fgAtShow;
    // 面板贴着任务栏的那条边（屏幕像素）。内容变多变少时窗口改高度，这条边不动、另一边伸缩。
    bool _pinned, _pinBottom;
    int _edgeY, _minY;
    Native.POINT _anchor;
    bool _fromTray, _updating, _showHidden;
    DateTime _hiddenAt;

    public Flyout(App app)
    {
        _app = app;
        Title = "声音切换";
        Width = 344;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -20000; Top = -20000;
        FontFamily = new FontFamily(Styles.TextFont);
        FontSize = 14;
        UseLayoutRounding = true;
        Background = Brushes.Transparent;
        Resources.MergedDictionaries.Add(Styles.Create());
        app.Theme.Apply(Resources);
        SetResourceReference(ForegroundProperty, "Label");
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            GlassFrameThickness = new Thickness(-1),
            ResizeBorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });

        _content = new StackPanel { RenderTransform = _slide };
        KeyboardNavigation.SetDirectionalNavigation(_content, KeyboardNavigationMode.Cycle);
        _out = BuildSection(false);
        _in = BuildSection(true);
        _content.Children.Add(Wrap(_out));
        _content.Children.Add(Spacer(14));
        _content.Children.Add(Wrap(_in));
        _content.Children.Add(BuildFooter());
        _root = new Border { Padding = new Thickness(12, 14, 12, 8), Child = _content };
        Content = _root;

        _poll = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (s, e) => { PollVolumes(); CheckFocusLost(); }, Dispatcher);
        _poll.Stop();

        Deactivated += (s, e) => HideFlyout();
        PreviewKeyDown += OnKey;
        DpiChanged += (s, e) => Dispatcher.BeginInvoke(new Action(Reposition), DispatcherPriority.Loaded);
    }

    // ---- 窗口外观：Win11 亚克力 + 圆角，工具窗口不进 Alt+Tab ----

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.AddExStyle(_hwnd, Native.WS_EX_TOOLWINDOW, Native.WS_EX_APPWINDOW);
        // 去掉系统菜单，否则 DWM 会在右上角画一个小 ×
        Native.ChangeStyle(_hwnd, Native.GWL_STYLE, 0, Native.WS_SYSMENU | Native.WS_MINIMIZEBOX | Native.WS_MAXIMIZEBOX);
        if (HwndSource.FromHwnd(_hwnd) is { } src)
        {
            src.CompositionTarget.BackgroundColor = Colors.Transparent;
            src.AddHook(WndProc);
        }
        Native.SetDwm(_hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, Native.DWMWCP_ROUND);
        ApplyDwmTheme();
        if (Native.SetDwm(_hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, Native.DWMSBT_TRANSIENTWINDOW) < 0)
            _root.SetResourceReference(Border.BackgroundProperty, "Solid");   // 老系统没有亚克力，用纯色
    }

    /// <summary>
    /// 内容变化（插拔设备、展开隐藏的设备、隐藏某个设备）时 WPF 会按 SizeToContent 改窗口高度，默认上边不动、往下长。
    /// 在 WM_WINDOWPOSCHANGING 里把同一次改动的 y 一起改掉，让贴任务栏的那条边原地不动：尺寸和位置一步到位，没有一帧跳动。
    /// </summary>
    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_WINDOWPOSCHANGING && _pinned)
        {
            var p = Marshal.PtrToStructure<Native.WINDOWPOS>(lParam);
            if ((p.flags & Native.SWP_NOSIZE) == 0)
            {
                if ((p.flags & Native.SWP_NOMOVE) != 0)
                {
                    Native.GetWindowRect(hwnd, out var r);
                    p.x = r.Left;
                    p.flags &= ~Native.SWP_NOMOVE;
                }
                p.y = _pinBottom ? Math.Max(_minY, _edgeY - p.cy) : _edgeY;
                Marshal.StructureToPtr(p, lParam, false);
            }
        }
        return IntPtr.Zero;
    }

    void ApplyDwmTheme()
    {
        if (_hwnd != IntPtr.Zero) Native.SetDwm(_hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, _app.Theme.Dark ? 1 : 0);
    }

    public void OnThemeChanged()
    {
        _app.Theme.Apply(Resources);
        ApplyDwmTheme();
        if (IsVisible) Refresh();
    }

    // ---- 显示 / 隐藏 ----

    /// <summary>托盘点击：开着就关；刚因为点托盘失焦关掉的不要立刻又打开。</summary>
    public void Toggle(bool fromTray)
    {
        if (IsVisible) { HideFlyout(); return; }
        if (fromTray && (DateTime.Now - _hiddenAt).TotalMilliseconds < 350) return;
        ShowFlyout(fromTray);
    }

    public void ShowFlyout(bool fromTray)
    {
        _fromTray = fromTray;
        Native.GetCursorPos(out _anchor);
        _showHidden = false;
        Refresh();

        // 先隐身（DWM cloak）显示、排好位置再现身，避免在旧位置闪一下
        var helper = new WindowInteropHelper(this);
        helper.EnsureHandle();
        Native.SetDwm(_hwnd, 13 /*DWMWA_CLOAK*/, 1);
        Show();
        Activate();
        Native.SetForegroundWindow(_hwnd);
        _fgAtShow = Native.GetForegroundWindow();
        UpdateLayout();
        Reposition();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            Reposition();
            Native.SetDwm(_hwnd, 13, 0);
            AnimateIn();
            if (!fromTray) _out.SelectedRow?.Focus();   // 快捷键打开：方向键 + 回车就能选
        }), DispatcherPriority.Loaded);
        _poll.Start();
    }

    /// <summary>系统不让抢前台时（比如从命令行启动）窗口没被激活，也就收不到失焦事件：前台一换就关。</summary>
    void CheckFocusLost()
    {
        if (IsActive) { _fgAtShow = _hwnd; return; }
        var fg = Native.GetForegroundWindow();
        if (fg != _fgAtShow && fg != _hwnd) HideFlyout();
    }

    public void HideFlyout()
    {
        if (!IsVisible) return;
        _poll.Stop();
        _pinned = false;
        Hide();
        _hiddenAt = DateTime.Now;
    }

    void AnimateIn()
    {
        if (!SystemParameters.ClientAreaAnimation) { _content.Opacity = 1; _slide.Y = 0; return; }
        bool fromTop = IsTopAnchored();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromTop ? -14 : 14, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        _content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }

    bool IsTopAnchored()
    {
        var wa = Native.WorkAreaAt(_anchor);
        var mon = Native.MonitorAt(_anchor);
        return wa.Top > mon.Top && _anchor.Y < (wa.Top + wa.Bottom) / 2;
    }

    /// <summary>贴着任务栏放：托盘点开的放在图标上方居中，快捷键打开的放在右下角（和系统面板一致）。</summary>
    void Reposition()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible) return;
        Native.GetWindowRect(_hwnd, out var r);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        var wa = Native.WorkAreaAt(_anchor);
        var mon = Native.MonitorAt(_anchor);
        int m = (int)Math.Round(12 * Native.GetDpiForWindow(_hwnd) / 96.0);

        int x = _fromTray ? _anchor.X - w / 2 : wa.Right - w - m;
        if (wa.Left > mon.Left && _fromTray) x = wa.Left + m;          // 任务栏在左边
        x = Math.Max(wa.Left + m, Math.Min(x, wa.Right - w - m));
        _pinBottom = !IsTopAnchored();
        _edgeY = _pinBottom ? wa.Bottom - m : wa.Top + m;
        _minY = wa.Top + m;
        _pinned = true;
        int y = _pinBottom ? Math.Max(_minY, _edgeY - h) : _edgeY;
        Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { HideFlyout(); e.Handled = true; }
    }

    // ---- 内容 ----

    static FrameworkElement Spacer(double h) => new Border { Height = h };

    static TextBlock Glyph(string g, double size, string brushKey)
    {
        var t = new TextBlock
        {
            Text = g, FontFamily = new FontFamily(Styles.IconFont), FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        return t;
    }

    static TextBlock Text(string s, double size, string brushKey)
    {
        var t = new TextBlock { Text = s, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        return t;
    }

    Section BuildSection(bool input)
    {
        var s = new Section { Input = input };

        s.MuteGlyph = Glyph(input ? Icons.Mic : Icons.Volume3, 16, "Label");
        s.Mute = new Button { Style = (Style)Resources["Plain"], Width = 36, Height = 32, Margin = new Thickness(4, 0, 0, 0), Content = s.MuteGlyph, Focusable = false };
        s.Mute.Click += (o, e) => ToggleMute(s);
        AutomationProperties.SetName(s.Mute, input ? "麦克风静音" : "输出静音");

        s.Slider = new Slider { Style = (Style)Resources["Volume"], Margin = new Thickness(6, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        s.Slider.ValueChanged += (o, e) => OnSlider(s);

        s.Value = Text("", 12, "Label2");
        s.Value.TextAlignment = TextAlignment.Right;
        s.Value.VerticalAlignment = VerticalAlignment.Center;
        System.Windows.Documents.Typography.SetNumeralAlignment(s.Value, FontNumeralAlignment.Tabular);

        s.List = new StackPanel();
        return s;
    }

    FrameworkElement Wrap(Section s)
    {
        var panel = new StackPanel();

        var header = Text(s.Input ? "输入" : "输出", 12, "Label2");
        header.Margin = new Thickness(4, 0, 0, 2);
        panel.Children.Add(header);

        var vol = new Grid { Margin = new Thickness(0, 0, 0, 8), Background = Brushes.Transparent };
        vol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        vol.ColumnDefinitions.Add(new ColumnDefinition());
        vol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        Grid.SetColumn(s.Slider, 1);
        Grid.SetColumn(s.Value, 2);
        vol.Children.Add(s.Mute);
        vol.Children.Add(s.Slider);
        vol.Children.Add(s.Value);
        vol.MouseWheel += (o, e) => { s.Slider.Value += Math.Sign(e.Delta) * 2; e.Handled = true; };
        panel.Children.Add(vol);

        var card = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(3), Child = s.List };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStroke");
        panel.Children.Add(card);
        return panel;
    }

    FrameworkElement BuildFooter()
    {
        var panel = new StackPanel();
        var line = new Border { Height = 1, Margin = new Thickness(-12, 14, -12, 6) };
        line.SetResourceReference(Border.BackgroundProperty, "Separator");
        panel.Children.Add(line);

        var row = new DockPanel { LastChildFill = false };
        var settings = FooterButton(Icons.Settings, "声音设置", () => App.Open("ms-settings:sound"));
        var mixer = FooterButton(Icons.Mixer, "音量合成器", () => App.Open("ms-settings:apps-volume"));
        DockPanel.SetDock(settings, Dock.Left);
        DockPanel.SetDock(mixer, Dock.Right);
        row.Children.Add(settings);
        row.Children.Add(mixer);
        panel.Children.Add(row);
        return panel;
    }

    Button FooterButton(string glyph, string text, Action click)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(Glyph(glyph, 14, "Label2"));
        var t = Text(text, 12, "Label");
        t.Margin = new Thickness(8, 0, 0, 1);
        t.VerticalAlignment = VerticalAlignment.Center;
        sp.Children.Add(t);
        var b = new Button { Style = (Style)Resources["Plain"], Padding = new Thickness(8, 6, 10, 6), Content = sp };
        b.Click += (o, e) => { HideFlyout(); click(); };
        AutomationProperties.SetName(b, text);
        return b;
    }

    /// <summary>重新读设备列表和音量。设备插拔、默认设备被别处改了也会调到这里。</summary>
    public void Refresh()
    {
        Fill(_out);
        Fill(_in);
        PollVolumes();
    }

    void Fill(Section s)
    {
        s.List.Children.Clear();
        s.SelectedRow = null;
        List<AudioDevice> all;
        try { all = _app.Devices.List(s.Input); }
        catch (Exception e) { Log.Write("枚举设备失败：" + e.Message); all = new(); }

        var hidden = _app.Settings.Hidden;
        var shown = all.Where(d => _showHidden || d.IsDefault || !hidden.Contains(d.Id)).ToList();
        s.DefaultId = all.FirstOrDefault(d => d.IsDefault)?.Id;

        if (all.Count == 0)
        {
            var empty = Text(s.Input ? "没有可用的输入设备" : "没有可用的输出设备", 12, "Label3");
            empty.Margin = new Thickness(10, 10, 10, 10);
            s.List.Children.Add(empty);
        }

        for (int i = 0; i < shown.Count; i++)
        {
            var row = Row(shown[i], hidden.Contains(shown[i].Id));
            if (i > 0) row.Margin = new Thickness(0, 2, 0, 0);
            if (shown[i].IsDefault) s.SelectedRow = row;
            s.List.Children.Add(row);
        }

        int moreHidden = all.Count - shown.Count;
        if (moreHidden > 0)
        {
            var more = new Button { Style = (Style)Resources["Plain"], Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 2, 0, 0), Content = Text($"另有 {moreHidden} 个已隐藏的设备", 12, "Label3") };
            more.Click += (o, e) => { _showHidden = true; Refresh(); };
            AutomationProperties.SetName(more, "显示已隐藏的设备");
            s.List.Children.Add(more);
        }
    }

    Button Row(AudioDevice d, bool isHidden)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });

        var icon = Glyph(Icons.For(d.Kind), 16, d.IsDefault ? "Accent" : "Label2");
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.Margin = new Thickness(2, 0, 0, 0);
        g.Children.Add(icon);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Text(d.Name, 14, "Label"));
        string sub = d.Adapter;
        if (d.IsDefaultComm && !d.IsDefault) sub = Join(sub, "通话默认");
        if (isHidden) sub = Join(sub, "已隐藏");
        if (sub.Length > 0) text.Children.Add(Text(sub, 12, "Label2"));
        Grid.SetColumn(text, 1);
        g.Children.Add(text);

        if (d.IsDefault)
        {
            var check = Glyph(Icons.Check, 14, "Accent");
            Grid.SetColumn(check, 2);
            g.Children.Add(check);
        }

        var b = new Button { Style = (Style)Resources["Plain"], Padding = new Thickness(8, 7, 6, 7), MinHeight = 44, Content = g, Tag = d, ToolTip = d.FullName };
        ToolTipService.SetInitialShowDelay(b, 900);
        if (d.IsDefault) b.SetResourceReference(BackgroundProperty, "AccentFill");
        if (isHidden) text.Opacity = 0.6;
        b.Click += (o, e) => Pick(d);
        AutomationProperties.SetName(b, d.FullName);
        // 右键、Shift+F10、菜单键都走这里；键盘打开时 CursorLeft/Top 为 -1，菜单放在这一行下面
        b.ContextMenuOpening += (o, e) =>
        {
            e.Handled = true;
            Native.POINT at;
            if (e.CursorLeft < 0) { var pt = b.PointToScreen(new Point(12, b.ActualHeight)); at = new Native.POINT { X = (int)pt.X, Y = (int)pt.Y }; }
            else Native.GetCursorPos(out at);
            RowMenu(d, at);
        };
        return b;
    }

    static string Join(string a, string b) => a.Length == 0 ? b : a + " · " + b;

    void Pick(AudioDevice d)
    {
        if (!d.IsDefault || (_app.Settings.AlsoCommunications && !d.IsDefaultComm))
            _app.SetDefault(d, showOsd: false);
        Refresh();
    }

    const int CmdDefault = 1, CmdComm = 2, CmdHide = 3, CmdUnhide = 4;

    void RowMenu(AudioDevice d, Native.POINT p)
    {
        bool hidden = _app.Settings.Hidden.Contains(d.Id);
        using var m = new NativeMenu();
        m.Item(CmdDefault, "设为默认设备", check: d.IsDefault, radio: true);
        m.Item(CmdComm, "设为通话默认设备（仅通话软件）", check: d.IsDefaultComm, radio: true);
        m.Separator();
        if (hidden) m.Item(CmdUnhide, "取消隐藏");
        else m.Item(CmdHide, "在列表中隐藏", enabled: !d.IsDefault);
        int cmd = m.Show(_hwnd, p.X, p.Y);
        switch (cmd)
        {
            case CmdDefault: _app.SetDefault(d, showOsd: false); break;
            case CmdComm: _app.SetCommunications(d); break;
            case CmdHide: _app.SetHidden(d.Id, true); break;
            case CmdUnhide: _app.SetHidden(d.Id, false); break;
            default: return;
        }
        Refresh();
    }

    // ---- 音量 ----

    void PollVolumes()
    {
        Poll(_out);
        Poll(_in);
    }

    void Poll(Section s)
    {
        if (s.Slider.IsMouseCaptureWithin) return;   // 正在拖，别跟用户抢
        var v = s.DefaultId == null ? null : _app.Devices.GetVolume(s.DefaultId);
        _updating = true;
        try
        {
            s.Slider.IsEnabled = v != null;
            s.Mute.IsEnabled = v != null;
            if (v is { } vol)
            {
                s.Slider.Value = Math.Round(vol.level * 100);
                s.Muted = vol.muted;
            }
            UpdateVolumeLook(s);
        }
        finally { _updating = false; }
    }

    void UpdateVolumeLook(Section s)
    {
        int level = (int)Math.Round(s.Slider.Value);
        bool on = s.Slider.IsEnabled;
        s.Value.Text = !on ? "" : s.Muted ? "静音" : level.ToString();
        s.MuteGlyph.Text = s.Input
            ? (s.Muted ? Icons.MicOff : Icons.Mic)
            : (s.Muted ? Icons.Mute : level == 0 ? Icons.Volume0 : level < 34 ? Icons.Volume1 : level < 67 ? Icons.Volume2 : Icons.Volume3);
        s.Slider.Opacity = s.Muted || !on ? 0.45 : 1;
        s.Mute.ToolTip = s.Muted ? "取消静音" : "静音";
    }

    void OnSlider(Section s)
    {
        if (_updating || s.DefaultId == null) return;
        _app.Devices.SetLevel(s.DefaultId, (float)(s.Slider.Value / 100));
        if (s.Muted && s.Slider.Value > 0)
        {
            _app.Devices.SetMute(s.DefaultId, false);   // 和系统一样：拖音量就自动取消静音
            s.Muted = false;
        }
        UpdateVolumeLook(s);
    }

    void ToggleMute(Section s)
    {
        if (s.DefaultId == null) return;
        s.Muted = !s.Muted;
        _app.Devices.SetMute(s.DefaultId, s.Muted);
        UpdateVolumeLook(s);
    }

    // ---- 自检（--test-resize）：窗口全程 DWM 隐身、不抢焦点，用户看不到 ----

    /// <summary>
    /// 临时（只在内存里）隐藏一个非默认设备，依次「打开 → 展开隐藏的设备（变高）→ 再收起（变矮）」，
    /// 记录每一步窗口的上下边：贴任务栏的那条边应该始终不动。
    /// </summary>
    public List<string> SelfTestResize()
    {
        var log = new List<string>();
        var victim = _app.Devices.List(false).Concat(_app.Devices.List(true)).FirstOrDefault(d => !d.IsDefault);
        if (victim == null) { log.Add("没有可临时隐藏的设备，跳过"); return log; }
        _app.Settings.Hidden.Add(victim.Id);
        log.Add("临时隐藏: " + victim.FullName);

        ShowActivated = false;
        _fromTray = false;
        Native.GetCursorPos(out _anchor);
        _showHidden = false;
        Refresh();
        new WindowInteropHelper(this).EnsureHandle();
        Native.SetDwm(_hwnd, 13 /*DWMWA_CLOAK*/, 1);
        Show();
        Pump();
        Reposition();
        Pump();
        log.Add("打开:           " + RectText());
        _showHidden = true; Refresh(); Pump();
        log.Add("展开（变高）:   " + RectText());
        _showHidden = false; Refresh(); Pump();
        log.Add("收起（变矮）:   " + RectText());
        _app.Settings.Hidden.Remove(victim.Id);
        HideFlyout();
        return log;
    }

    void Pump()
    {
        UpdateLayout();
        Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ContextIdle);
    }

    string RectText()
    {
        Native.GetWindowRect(_hwnd, out var r);
        return $"top={r.Top} bottom={r.Bottom} height={r.Bottom - r.Top}";
    }

    // ---- 预览：不弹窗，直接渲染成图片（自检用） ----

    public FrameworkElement PreviewRoot()
    {
        _root.SetResourceReference(Border.BackgroundProperty, "Solid");
        _showHidden = false;
        Refresh();
        return _root;
    }
}
