using System.Runtime.InteropServices;

namespace GeekFan.App;

/// <summary>
/// Window size in logical pixels (96 DPI), turned into physical pixels for one monitor. The app is
/// PerMonitorV2, so WinForms works in physical pixels: 1280×800 logical is 1920×1200 on the 150 % main
/// screen and 2560×1600 on the 200 % laptop panel. The page is laid out for a 1280×800 content area.
/// </summary>
internal static class WindowPlacement
{
    public static readonly Size Content = new(1280, 800);
    public static readonly Size MinContent = new(1000, 720);

    /// <summary>Keeps a little of the work area free so the window never touches the taskbar.</summary>
    private const int MarginLogical = 16;

    /// <summary>Effective DPI of the monitor that shows <paramref name="screen"/>; 96 if Windows cannot say.</summary>
    public static int DpiOf(Screen screen)
    {
        try
        {
            var b = screen.Bounds;
            var monitor = MonitorFromPoint(new POINT { X = b.X + b.Width / 2, Y = b.Y + b.Height / 2 }, MonitorDefaultToNearest);
            return GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX > 0 ? (int)dpiX : 96;
        }
        catch
        {
            return 96;
        }
    }

    /// <summary>
    /// Window bounds and minimum size for a client area of <see cref="Content"/> logical pixels at
    /// <paramref name="dpi"/>, centred in <paramref name="workArea"/> (physical pixels). A work area too
    /// small for it shrinks the window to fit, never below what fits.
    /// </summary>
    public static (Rectangle Bounds, Size Minimum) Compute(int dpi, Rectangle workArea, int style, int exStyle)
    {
        var frame = FrameSize(dpi, style, exStyle);
        var margin = Scale(MarginLogical, dpi);
        var maxWidth = Math.Max(1, workArea.Width - 2 * margin);
        var maxHeight = Math.Max(1, workArea.Height - 2 * margin);

        var width = Math.Min(Scale(Content.Width, dpi) + frame.Width, maxWidth);
        var height = Math.Min(Scale(Content.Height, dpi) + frame.Height, maxHeight);
        var minimum = new Size(
            Math.Min(Scale(MinContent.Width, dpi) + frame.Width, width),
            Math.Min(Scale(MinContent.Height, dpi) + frame.Height, height));
        var bounds = new Rectangle(
            workArea.X + (workArea.Width - width) / 2,
            workArea.Y + (workArea.Height - height) / 2,
            width,
            height);
        return (bounds, minimum);
    }

    public static Size MinimumFor(int dpi, int style, int exStyle)
    {
        var frame = FrameSize(dpi, style, exStyle);
        return new Size(Scale(MinContent.Width, dpi) + frame.Width, Scale(MinContent.Height, dpi) + frame.Height);
    }

    internal static int Scale(int logical, int dpi) => (int)Math.Round(logical * dpi / 96.0);

    /// <summary>Title bar and borders at this DPI, as Windows itself adds them around a client area.</summary>
    private static Size FrameSize(int dpi, int style, int exStyle)
    {
        var rect = new RECT();
        try
        {
            if (AdjustWindowRectExForDpi(ref rect, style, false, exStyle, (uint)dpi))
                return new Size(rect.Right - rect.Left, rect.Bottom - rect.Top);
        }
        catch
        {
        }
        // Windows 11 at 96 DPI: 8 px resize borders and a 31 px caption.
        return new Size(Scale(16, dpi), Scale(39, dpi));
    }

    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustWindowRectExForDpi(ref RECT rect, int style, [MarshalAs(UnmanagedType.Bool)] bool menu, int exStyle, uint dpi);
}
