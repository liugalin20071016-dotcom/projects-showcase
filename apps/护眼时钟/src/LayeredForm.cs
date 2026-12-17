using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace EyeCare
{
    class Hot
    {
        public string Id;
        public RectangleF R;
        public MethodInvoker Act;
    }

    /// <summary>
    /// 逐像素透明的无边框窗口：整个界面画到一张位图上，用 UpdateLayeredWindow 推到屏幕，
    /// 所以圆角、阴影都是平滑的。Win7 起完全支持。
    /// </summary>
    abstract class LayeredForm : Form
    {
        protected readonly float S;
        protected readonly int M;
        protected int CW, CH;
        public byte Alpha = 255;
        protected readonly List<Hot> hots = new List<Hot>();
        protected string hover, pressed;

        protected LayeredForm(int cw, int ch, int margin)
        {
            CW = cw; CH = ch; M = margin;
            S = Theme.Dpi;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            Size = new Size(PW, PH);
        }

        protected int PW { get { return (int)Math.Ceiling((CW + 2 * M) * S); } }
        protected int PH { get { return (int)Math.Ceiling((CH + 2 * M) * S); } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80000; // WS_EX_LAYERED
                return cp;
            }
        }

        protected abstract void Render(Graphics g);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Redraw();
        }

        public void Redraw()
        {
            if (!IsHandleCreated || IsDisposed) return;
            if (WindowState == FormWindowState.Minimized) return;
            using (Bitmap bmp = new Bitmap(PW, PH, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.ScaleTransform(S, S);
                    g.TranslateTransform(M, M);
                    hots.Clear();
                    Render(g);
                }
                Push(bmp);
            }
        }

        void Push(Bitmap bmp)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr mem = CreateCompatibleDC(screen);
            IntPtr hb = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hb = bmp.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(mem, hb);
                SIZE sz = new SIZE(bmp.Width, bmp.Height);
                POINT src = new POINT(0, 0);
                BLENDFUNCTION bf = new BLENDFUNCTION();
                bf.BlendOp = 0; bf.BlendFlags = 0; bf.SourceConstantAlpha = Alpha; bf.AlphaFormat = 1;
                UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref sz, mem, ref src, 0, ref bf, 2);
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screen);
                if (hb != IntPtr.Zero) { SelectObject(mem, old); DeleteObject(hb); }
                DeleteDC(mem);
            }
        }

        // ---------- 热区 / 鼠标 ----------
        protected void AddHot(string id, RectangleF r, MethodInvoker act)
        {
            Hot h = new Hot(); h.Id = id; h.R = r; h.Act = act; hots.Add(h);
        }

        Hot HitTest(Point p)
        {
            PointF l = new PointF(p.X / S - M, p.Y / S - M);
            for (int i = hots.Count - 1; i >= 0; i--)
                if (hots[i].R.Contains(l)) return hots[i];
            return null;
        }

        protected virtual bool Draggable { get { return true; } }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Hot h = HitTest(e.Location);
            string id = h == null ? null : h.Id;
            Cursor = h == null ? Cursors.Default : Cursors.Hand;
            if (id != hover) { hover = id; Redraw(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != null || pressed != null) { hover = null; pressed = null; Redraw(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Hot h = HitTest(e.Location);
            if (h == null)
            {
                if (Draggable) { ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); }
                else OnBackgroundClick();
                return;
            }
            pressed = h.Id;
            Redraw();
        }

        protected virtual void OnBackgroundClick() { }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            Hot h = HitTest(e.Location);
            string was = pressed;
            pressed = null;
            if (h != null && h.Id == was && h.Act != null) h.Act();
            if (!IsDisposed) Redraw();
        }

        // ---------- Win32 ----------
        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int x, y; public POINT(int x, int y) { this.x = x; this.y = y; } }
        [StructLayout(LayoutKind.Sequential)]
        struct SIZE { public int cx, cy; public SIZE(int cx, int cy) { this.cx = cx; this.cy = cy; } }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);
    }
}
