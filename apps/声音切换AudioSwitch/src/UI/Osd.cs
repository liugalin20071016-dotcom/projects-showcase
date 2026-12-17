using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace AudioSwitch.UI;

/// <summary>快捷键切换后在屏幕下方闪一下的提示条：不抢焦点、点击穿透，1.6 秒后淡出。</summary>
sealed class Osd : Window
{
    readonly App _app;
    readonly TextBlock _glyph, _title, _sub;
    readonly Border _card;
    readonly DispatcherTimer _timer;

    public Osd(App app)
    {
        _app = app;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -20000; Top = -20000;
        FontFamily = new FontFamily(Styles.TextFont);
        UseLayoutRounding = true;
        app.Theme.Apply(Resources);

        _glyph = new TextBlock { FontFamily = new FontFamily(Styles.IconFont), FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
        _glyph.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _title = new TextBlock { FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 };
        _title.SetResourceReference(TextBlock.ForegroundProperty, "Label");
        _sub = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 };
        _sub.SetResourceReference(TextBlock.ForegroundProperty, "Label2");

        var text = new StackPanel { Margin = new Thickness(14, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(_title);
        text.Children.Add(_sub);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_glyph);
        row.Children.Add(text);

        _card = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 12, 22, 12),
            Margin = new Thickness(24),   // 给阴影留地方
            MinWidth = 220,
            Child = row,
            Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Direction = 270, Opacity = 0.16 },
        };
        _card.SetResourceReference(Border.BackgroundProperty, "OsdFill");
        _card.SetResourceReference(Border.BorderBrushProperty, "CardStroke");
        Content = _card;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _timer.Tick += (s, e) => { _timer.Stop(); FadeOut(); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.AddExStyle(hwnd, Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TRANSPARENT);
    }

    public void OnThemeChanged() => _app.Theme.Apply(Resources);

    /// <summary>warn = 提醒类（橙色图标，停留 4.5 秒，给人看清是哪个程序）。</summary>
    public void Flash(string glyph, string title, string sub, bool warn = false)
    {
        _glyph.SetResourceReference(TextBlock.ForegroundProperty, warn ? "Warn" : "Accent");
        _timer.Interval = TimeSpan.FromMilliseconds(warn ? 4500 : 1600);
        _glyph.Text = glyph;
        _title.Text = title;
        _sub.Text = sub;
        _sub.Visibility = sub.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        if (!IsVisible) Show();
        UpdateLayout();

        // 放在鼠标所在屏幕的下方居中，离任务栏一段距离
        Native.GetCursorPos(out var p);
        var wa = Native.WorkAreaAt(p);
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.GetWindowRect(hwnd, out var r);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        double s = Native.GetDpiForWindow(hwnd) / 96.0;
        int x = (wa.Left + wa.Right - w) / 2;
        int y = wa.Bottom - h - (int)(56 * s);
        Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);

        _timer.Stop();
        _timer.Start();
    }

    void FadeOut()
    {
        var a = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
        a.Completed += (s, e) => { if (Opacity == 0) Hide(); };
        BeginAnimation(OpacityProperty, a);
    }

    public FrameworkElement PreviewRoot(string glyph, string title, string sub, bool warn = false)
    {
        _glyph.Text = glyph; _title.Text = title; _sub.Text = sub;
        if (warn) _glyph.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        return _card;
    }
}
