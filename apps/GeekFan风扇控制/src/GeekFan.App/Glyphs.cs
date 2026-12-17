using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace GeekFan.App;

internal enum TrayTone
{
    Active,
    Idle,
    Attention,
    Offline
}

/// <summary>Draws the four-blade fan glyph used by the tray icon (same geometry as scripts/Build-Icon.ps1).</summary>
internal static class Glyphs
{
    public static void DrawFan(Graphics g, PointF center, float radius, Color color)
    {
        using var brush = new SolidBrush(color);
        using var path = new GraphicsPath();
        for (var blade = 0; blade < 4; blade++)
        {
            var a = blade * 90f;
            PointF P(double r, double degrees)
            {
                var rad = (a + degrees - 90) * Math.PI / 180;
                return new PointF(center.X + (float)(r * radius * Math.Cos(rad)), center.Y + (float)(r * radius * Math.Sin(rad)));
            }
            path.StartFigure();
            path.AddBezier(P(0.12, -40), P(0.62, -44), P(1.02, -14), P(0.97, 22));
            path.AddBezier(P(0.97, 22), P(0.78, 34), P(0.42, 14), P(0.12, 40));
            path.CloseFigure();
        }
        g.FillPath(brush, path);
        var hub = radius * 0.2f;
        g.FillEllipse(brush, center.X - hub, center.Y - hub, hub * 2, hub * 2);
    }

    public static Icon TrayIcon(TrayTone tone, bool darkTaskbar)
    {
        const int size = 32;
        using var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var ink = darkTaskbar ? Color.White : Color.FromArgb(28, 28, 30);
            DrawFan(g, new PointF(15f, 15f), 14f, ink);

            var dot = tone switch
            {
                TrayTone.Active => Color.FromArgb(52, 199, 89),
                TrayTone.Attention => Color.FromArgb(255, 149, 0),
                TrayTone.Offline => Color.FromArgb(255, 59, 48),
                _ => (Color?)null
            };
            if (dot is { } fill)
            {
                // Punch a ring out of the glyph so the dot reads at 16 px.
                using var clear = new SolidBrush(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceCopy;
                g.FillEllipse(clear, 17, 17, 15, 15);
                g.CompositingMode = CompositingMode.SourceOver;
                using var brush = new SolidBrush(fill);
                g.FillEllipse(brush, 19.5f, 19.5f, 11, 11);
            }
        }
        var handle = bitmap.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(handle).Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public static Icon AppIcon(int size)
    {
        using var stream = typeof(Glyphs).Assembly.GetManifestResourceStream("GeekFan.ico");
        return stream is null ? (Icon)SystemIcons.Application.Clone() : new Icon(stream, size, size);
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
