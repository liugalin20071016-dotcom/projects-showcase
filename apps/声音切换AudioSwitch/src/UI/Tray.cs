using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AudioSwitch.UI;

/// <summary>托盘图标：左键开面板，右键原生菜单。图标是 Fluent 字体画的耳麦，跟着任务栏深浅色变。</summary>
sealed class Tray : IDisposable
{
    readonly NotifyIcon _ni = new();
    IntPtr _hIcon;

    public event Action? LeftClick;
    public event Action? RightClick;

    public Tray()
    {
        _ni.MouseUp += (s, e) =>
        {
            if (e.Button == MouseButtons.Left) LeftClick?.Invoke();
            else if (e.Button == MouseButtons.Right) RightClick?.Invoke();
        };
    }

    public void Show() => _ni.Visible = true;

    public void SetTooltip(string text)
    {
        // .NET Framework 限制 63 个字符，超了会抛异常
        _ni.Text = text.Length > 63 ? text.Substring(0, 62) + "…" : text;
    }

    public void SetIcon(bool darkTaskbar)
    {
        int size = SystemInformation.SmallIconSize.Width;
        var old = _hIcon;
        using (var bmp = Render(darkTaskbar, size))
            _hIcon = bmp.GetHicon();
        _ni.Icon = Icon.FromHandle(_hIcon);
        if (old != IntPtr.Zero) DestroyIcon(old);
    }

    public static Bitmap Render(bool darkTaskbar, int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        // 不能用 DrawString 往 size×size 的框里画：图标字体的行高比框高，GDI+ 会整行不画（图标变透明）。
        // 改成取字形轮廓，按实际笔画的外框居中、缩到 92% 再填充。
        using var path = new GraphicsPath();
        using (var family = new FontFamily("Segoe Fluent Icons"))
            path.AddString(Icons.Headset, family, 0, size, PointF.Empty, StringFormat.GenericTypographic);
        var b = path.GetBounds();
        if (b.Width > 0 && b.Height > 0)
        {
            float scale = Math.Min(1f, size * 0.92f / Math.Max(b.Width, b.Height));
            using var m = new Matrix();
            m.Translate(size / 2f, size / 2f);
            m.Scale(scale, scale);
            m.Translate(-(b.X + b.Width / 2), -(b.Y + b.Height / 2));
            path.Transform(m);
        }
        using var brush = new SolidBrush(darkTaskbar ? Color.White : Color.Black);
        g.FillPath(brush, path);
        return bmp;
    }

    public void Dispose()
    {
        _ni.Visible = false;
        _ni.Dispose();
        if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
    }

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
}

/// <summary>隐藏的消息窗口：收全局快捷键、系统主题变化，兼做原生菜单的宿主。</summary>
sealed class MessageWindow : NativeWindow, IDisposable
{
    public event Action<int>? Hotkey;
    public event Action? ThemeMaybeChanged;

    public MessageWindow()
    {
        CreateHandle(new CreateParams { Caption = "AudioSwitch.Messages" });
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case Native.WM_HOTKEY:
                Hotkey?.Invoke(m.WParam.ToInt32());
                break;
            case 0x001A: // WM_SETTINGCHANGE（"ImmersiveColorSet" = 深浅色切换）
            case 0x0320: // WM_DWMCOLORIZATIONCOLORCHANGED（强调色）
                ThemeMaybeChanged?.Invoke();
                break;
        }
        base.WndProc(ref m);
    }

    public void Dispose() => DestroyHandle();
}
