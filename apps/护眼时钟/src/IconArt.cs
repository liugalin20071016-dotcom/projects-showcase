using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace EyeCare
{
    /// <summary>程序图标：圆角绿底 + 白色眼睛。托盘图标和 exe 图标都由这里画。</summary>
    static class IconArt
    {
        public static void Draw(Graphics g, RectangleF r)
        {
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float n = r.Width;
            using (LinearGradientBrush bg = new LinearGradientBrush(r, Color.FromArgb(0x84, 0xBF, 0xA9), Color.FromArgb(0x47, 0x86, 0x72), 55f))
                Theme.FillRound(g, bg, r, n * 0.24f);

            float cx = r.X + n * 0.5f, cy = r.Y + n * 0.53f;
            using (GraphicsPath eye = new GraphicsPath())
            {
                PointF L = new PointF(r.X + n * 0.14f, cy);
                PointF R = new PointF(r.X + n * 0.86f, cy);
                eye.AddBezier(L, new PointF(r.X + n * 0.33f, cy - n * 0.33f), new PointF(r.X + n * 0.67f, cy - n * 0.33f), R);
                eye.AddBezier(R, new PointF(r.X + n * 0.67f, cy + n * 0.33f), new PointF(r.X + n * 0.33f, cy + n * 0.33f), L);
                eye.CloseFigure();
                using (SolidBrush w = new SolidBrush(Color.White)) g.FillPath(w, eye);
            }
            float ir = n * (n <= 20 ? 0.17f : 0.155f);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(0x3C, 0x78, 0x65)))
                g.FillEllipse(b, cx - ir, cy - ir, ir * 2, ir * 2);
            if (n > 20)
            {
                float pr = n * 0.07f;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0x1F, 0x45, 0x3A)))
                    g.FillEllipse(b, cx - pr, cy - pr, pr * 2, pr * 2);
                float hr = n * 0.035f;
                using (SolidBrush b = new SolidBrush(Color.White))
                    g.FillEllipse(b, cx + n * 0.045f - hr, cy - n * 0.05f - hr, hr * 2, hr * 2);
            }
            g.SmoothingMode = old;
        }

        public static Bitmap Bitmap(int size)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float pad = size >= 32 ? size * 0.03f : 0f;
                Draw(g, new RectangleF(pad, pad, size - pad * 2, size - pad * 2));
            }
            return bmp;
        }

        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);

        /// <summary>
        /// 托盘里的“数字图标”：绿底白字显示还剩几分钟；暂停时橙底；返回 HICON，用完要 DestroyIcon。
        /// </summary>
        public static IntPtr TrayNumber(int size, string text, Color bg)
        {
            using (Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    Theme.FillRound(g, bg, new RectangleF(0, 0, size, size), size * 0.22f);
                    float px = text.Length <= 1 ? size * 0.80f : text.Length == 2 ? size * 0.70f : size * 0.50f;
                    using (Font f = new Font("Arial", px, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
                    using (SolidBrush b = new SolidBrush(Color.White))
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        SizeF sz = g.MeasureString(text, f, 1000, sf);
                        // 文字太宽就横向压一下，保证两位数在 16px 里也放得下
                        float sx = Math.Min(1f, (size - 1f) / Math.Max(1f, sz.Width));
                        g.TranslateTransform(size / 2f, size / 2f + size * 0.04f);
                        g.ScaleTransform(sx, 1f);
                        g.DrawString(text, f, b, new PointF(0, 0), sf);
                    }
                }
                return bmp.GetHicon();
            }
        }

        /// <summary>开发用：把各种尺寸的托盘图标画到一张预览图上。</summary>
        public static void TrayPreview(string path)
        {
            int[] sizes = { 16, 20, 24, 32 };
            string[] texts = { "1", "5", "18", "99", "2h", "II" };
            using (Bitmap sheet = new Bitmap(texts.Length * 40 + 8, sizes.Length * 40 + 8))
            using (Graphics g = Graphics.FromImage(sheet))
            {
                g.Clear(Color.FromArgb(0xE8, 0xEC, 0xF2));
                for (int r = 0; r < sizes.Length; r++)
                    for (int c = 0; c < texts.Length; c++)
                    {
                        IntPtr h = TrayNumber(sizes[r], texts[c], texts[c] == "II" ? Theme.Amber : Theme.Sage);
                        using (Icon ic = Icon.FromHandle(h)) g.DrawIcon(ic, 8 + c * 40, 8 + r * 40);
                        DestroyIcon(h);
                    }
                sheet.Save(path, ImageFormat.Png);
            }
        }

        public static IntPtr TrayEye(int size)
        {
            using (Bitmap b = Bitmap(size)) return b.GetHicon();
        }

        public static Icon MakeIcon(int size)
        {
            using (Bitmap b = Bitmap(size))
            {
                IntPtr h = b.GetHicon();
                Icon tmp = Icon.FromHandle(h);
                Icon ic = (Icon)tmp.Clone();
                tmp.Dispose();
                DestroyIcon(h);
                return ic;
            }
        }

        /// <summary>导出多尺寸 .ico（编译 exe 图标时用）。</summary>
        public static void ExportIco(string path)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
            List<byte[]> data = new List<byte[]>();
            foreach (int s in sizes)
            {
                using (Bitmap b = Bitmap(s))
                {
                    if (s >= 256)
                    {
                        using (MemoryStream ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); data.Add(ms.ToArray()); }
                    }
                    else data.Add(Dib(b));
                }
            }
            using (BinaryWriter w = new BinaryWriter(File.Create(path)))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    int s = sizes[i];
                    w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
                    w.Write((byte)0); w.Write((byte)0);
                    w.Write((short)1); w.Write((short)32);
                    w.Write(data[i].Length); w.Write(offset);
                    offset += data[i].Length;
                }
                foreach (byte[] d in data) w.Write(d);
            }
        }

        static byte[] Dib(Bitmap b)
        {
            int s = b.Width;
            int maskRow = ((s + 31) / 32) * 4;
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32);
            w.Write(0); w.Write(s * s * 4 + maskRow * s); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            BitmapData bd = b.LockBits(new Rectangle(0, 0, s, s), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            byte[] px = new byte[bd.Stride * s];
            Marshal.Copy(bd.Scan0, px, 0, px.Length);
            b.UnlockBits(bd);
            for (int y = s - 1; y >= 0; y--) w.Write(px, y * bd.Stride, s * 4);
            w.Write(new byte[maskRow * s]);
            w.Flush();
            return ms.ToArray();
        }
    }
}
