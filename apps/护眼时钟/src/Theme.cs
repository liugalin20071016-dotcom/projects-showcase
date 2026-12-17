using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace EyeCare
{
    static class Theme
    {
        public static float Dpi = 1f;

        public static readonly Color Card = Color.FromArgb(0xFA, 0xF8, 0xF3);
        public static readonly Color Ink = Color.FromArgb(0x2C, 0x3A, 0x35);
        public static readonly Color Sub = Color.FromArgb(0x84, 0x90, 0x8A);
        public static readonly Color Faint = Color.FromArgb(0xB4, 0xBC, 0xB7);
        public static readonly Color Sage = Color.FromArgb(0x5E, 0x9C, 0x88);
        public static readonly Color SageDark = Color.FromArgb(0x46, 0x7A, 0x69);
        public static readonly Color SageSoft = Color.FromArgb(0xA9, 0xD1, 0xC2);
        public static readonly Color SageTint = Color.FromArgb(0xE4, 0xF0, 0xEA);
        public static readonly Color Track = Color.FromArgb(0xEC, 0xE8, 0xDF);
        public static readonly Color Panel = Color.FromArgb(0xF1, 0xEE, 0xE6);
        public static readonly Color Line = Color.FromArgb(0xE4, 0xE0, 0xD6);
        public static readonly Color Amber = Color.FromArgb(0xD9, 0x9A, 0x4E);
        public static readonly Color AmberTint = Color.FromArgb(0xF8, 0xEB, 0xD9);
        public static readonly Color Night1 = Color.FromArgb(0x1A, 0x33, 0x2C);
        public static readonly Color Night2 = Color.FromArgb(0x2D, 0x56, 0x48);
        public static readonly Color Cream = Color.FromArgb(0xF4, 0xEF, 0xE3);

        static readonly Dictionary<string, Font> cache = new Dictionary<string, Font>();

        /// <summary>中文字体（微软雅黑），大小单位为逻辑像素。</summary>
        public static Font Cn(float px, bool bold)
        {
            return Get("Microsoft YaHei", px, bold ? FontStyle.Bold : FontStyle.Regular);
        }

        /// <summary>数字字体（Segoe UI Light，Win7 自带）。</summary>
        public static Font Num(float px)
        {
            return Get("Segoe UI Light", px, FontStyle.Regular);
        }

        static Font Get(string family, float px, FontStyle st)
        {
            string key = family + "|" + px + "|" + st;
            Font f;
            if (!cache.TryGetValue(key, out f))
            {
                try { f = new Font(family, px, st, GraphicsUnit.Pixel); }
                catch { f = new Font(FontFamily.GenericSansSerif, px, st, GraphicsUnit.Pixel); }
                cache[key] = f;
            }
            return f;
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Brush b, RectangleF r, float rad)
        {
            using (GraphicsPath p = Round(r, rad)) g.FillPath(b, p);
        }

        public static void FillRound(Graphics g, Color c, RectangleF r, float rad)
        {
            using (SolidBrush b = new SolidBrush(c)) FillRound(g, b, r, rad);
        }

        public static void DrawRound(Graphics g, Color c, float w, RectangleF r, float rad)
        {
            using (GraphicsPath p = Round(r, rad))
            using (Pen pen = new Pen(c, w)) g.DrawPath(pen, p);
        }

        /// <summary>柔和的卡片阴影。</summary>
        public static void Shadow(Graphics g, RectangleF r, float rad, int spread, int strength)
        {
            for (int i = spread; i >= 1; i--)
            {
                float t = 1f - (float)i / (spread + 1);
                int a = (int)(strength * t * t);
                if (a <= 0) continue;
                RectangleF rr = r;
                rr.Inflate(i, i);
                rr.Offset(0, i * 0.35f);
                using (GraphicsPath p = Round(rr, rad + i))
                using (Pen pen = new Pen(Color.FromArgb(a, 20, 40, 32), 1.6f))
                    g.DrawPath(pen, p);
            }
        }

        public static void Text(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment h, StringAlignment v)
        {
            using (StringFormat sf = new StringFormat())
            using (SolidBrush b = new SolidBrush(c))
            {
                sf.Alignment = h;
                sf.LineAlignment = v;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                sf.Trimming = StringTrimming.None;
                g.DrawString(s, f, b, r, sf);
            }
        }

        public static void Center(Graphics g, string s, Font f, Color c, RectangleF r)
        {
            Text(g, s, f, c, r, StringAlignment.Center, StringAlignment.Center);
        }

        public static Color Mix(Color a, Color b, float t)
        {
            if (t < 0) t = 0; if (t > 1) t = 1;
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t),
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        public static Color A(Color c, int alpha)
        {
            if (alpha < 0) alpha = 0; if (alpha > 255) alpha = 255;
            return Color.FromArgb(alpha, c);
        }

        public static string Clock(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            int total = (int)Math.Ceiling(t.TotalSeconds);
            return string.Format("{0:00}:{1:00}", total / 60, total % 60);
        }
    }
}
