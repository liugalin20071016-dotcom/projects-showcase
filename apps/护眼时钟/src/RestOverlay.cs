using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace EyeCare
{
    /// <summary>休息时铺满屏幕的深绿色画面：倒计时、呼吸引导、护眼小贴士。</summary>
    class RestOverlay : Form
    {
        static readonly string[] Tips =
        {
            "看看窗外远处的绿树，越远越好",
            "慢慢眨眼十次，让泪水滋润眼睛",
            "闭上眼睛，轻轻转动眼球",
            "把手心搓热，轻轻捂住眼睛",
            "站起来走一走，喝口温水",
            "闭眼深呼吸，什么都不用想",
        };

        readonly App app;
        public readonly bool IsPrimary;
        readonly Timer anim;
        readonly DateTime shownAt;
        readonly int tipOffset;
        Bitmap bg;
        float T = 1f;           // 绘制缩放（含 DPI）
        float LW, LH, cx, cy;   // 逻辑尺寸
        RectangleF btnPause, btnLater, btnSkip;
        string hoverBtn;
        bool closing, allowClose;

        public RestOverlay(App app, Screen screen, bool primary)
        {
            this.app = app;
            IsPrimary = primary;
            shownAt = DateTime.Now;
            tipOffset = new Random().Next(Tips.Length);

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = screen.Bounds;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = Theme.Night1;
            Text = "休息一下";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

            anim = new Timer();
            anim.Interval = 66; // 约 15 帧/秒，老电脑也不吃力
            anim.Tick += delegate { Step(); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000; // 不出现在 Alt+Tab；不抢输入焦点
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        /// <summary>重新置顶，但不激活窗口（不影响正在打字的输入框）。</summary>
        void KeepOnTop()
        {
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // TOPMOST, NOSIZE|NOMOVE|NOACTIVATE
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            anim.Start();
        }

        public void FadeClose()
        {
            closing = true;
            if (!anim.Enabled) anim.Start();
        }

        public void ForceClose()
        {
            allowClose = true;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!allowClose) { e.Cancel = true; return; } // 不让 Alt+F4 误关
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            anim.Stop();
            anim.Dispose();
            if (bg != null) bg.Dispose();
            base.OnFormClosed(e);
        }

        int frame;
        void Step()
        {
            // 全屏半透明渐变在老电脑/高分屏上很吃性能，所以直接显示、直接关闭
            if (closing) { anim.Stop(); allowClose = true; Close(); return; }
            if (IsPrimary && bg != null)
            {
                frame++;
                // 动画区域：中间圆环 + 小贴士
                RectangleF dyn = new RectangleF(cx - 360, cy - 175, 720, 380);
                Invalidate(Px(dyn));
                if (frame % 15 == 0) KeepOnTop(); // 保持在最前面
            }
        }

        Rectangle Px(RectangleF r)
        {
            return Rectangle.FromLTRB((int)Math.Floor(r.Left * T) - 2, (int)Math.Floor(r.Top * T) - 2,
                                      (int)Math.Ceiling(r.Right * T) + 2, (int)Math.Ceiling(r.Bottom * T) + 2);
        }

        void Layout0()
        {
            float s = Theme.Dpi;
            float rawH = ClientSize.Height / s, rawW = ClientSize.Width / s;
            T = s * Math.Min(1f, Math.Min(rawH / 660f, rawW / 760f));
            LW = ClientSize.Width / T; LH = ClientSize.Height / T;
            cx = LW / 2; cy = LH / 2 + 6;
            const float bw = 136, gap = 14;
            btnPause = new RectangleF(cx - bw * 1.5f - gap, cy + 236, bw, 44);
            btnLater = new RectangleF(cx - bw / 2, cy + 236, bw, 44);
            btnSkip = new RectangleF(cx + bw / 2 + gap, cy + 236, bw, 44);
        }

        void BuildBackground()
        {
            Layout0();
            bg = new Bitmap(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height), PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bg))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle all = new Rectangle(0, 0, bg.Width, bg.Height);
                using (LinearGradientBrush lb = new LinearGradientBrush(all, Theme.Night1, Theme.Night2, 90f))
                    g.FillRectangle(lb, all);
                // 柔光
                g.ScaleTransform(T, T);
                Glow(g, cx, cy, 420, Color.FromArgb(34, 0xC9, 0xE4, 0xD6));
                Glow(g, LW * 0.12f, LH * 0.15f, 360, Color.FromArgb(18, 0xE9, 0xDF, 0xC4));
                Glow(g, LW * 0.9f, LH * 0.92f, 420, Color.FromArgb(22, 0x9F, 0xD0, 0xB8));
            }
        }

        static void Glow(Graphics g, float x, float y, float r, Color c)
        {
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(x - r, y - r, r * 2, r * 2);
                using (PathGradientBrush pb = new PathGradientBrush(p))
                {
                    pb.CenterColor = c;
                    pb.SurroundColors = new Color[] { Color.FromArgb(0, c) };
                    g.FillPath(pb, p);
                }
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (bg == null || bg.Width != ClientSize.Width || bg.Height != ClientSize.Height)
            {
                if (bg != null) bg.Dispose();
                BuildBackground();
            }
            Graphics g = e.Graphics;
            g.CompositingQuality = CompositingQuality.HighSpeed;
            g.DrawImage(bg, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
            if (!IsPrimary) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.ScaleTransform(T, T);

            Color cream = Theme.Cream;
            double el = (DateTime.Now - shownAt).TotalSeconds;

            Theme.Center(g, "现在是休息时间", Theme.Cn(15, false), Theme.A(cream, 140), new RectangleF(0, cy - 292, LW, 26));
            Theme.Center(g, "让眼睛休息一下吧", Theme.Cn(36, false), cream, new RectangleF(0, cy - 262, LW, 56));

            // 呼吸圆：8 秒一个循环
            double cyc = el % 8.0;
            float br = (float)((1 - Math.Cos(el / 8.0 * 2 * Math.PI)) / 2);
            float rr = 96 + 16 * br;
            using (SolidBrush b = new SolidBrush(Color.FromArgb((int)(16 + 20 * br), cream)))
                g.FillEllipse(b, cx - rr, cy - rr, rr * 2, rr * 2);
            float r2 = rr * 0.78f;
            using (SolidBrush b = new SolidBrush(Color.FromArgb((int)(10 + 12 * br), cream)))
                g.FillEllipse(b, cx - r2, cy - r2, r2 * 2, r2 * 2);

            // 倒计时圆环
            float R = 138;
            RectangleF ring = new RectangleF(cx - R, cy - R, R * 2, R * 2);
            using (Pen p = new Pen(Color.FromArgb(38, cream), 3)) g.DrawEllipse(p, ring);
            double total = Math.Max(1, app.RestTotal.TotalSeconds);
            float prog = (float)(app.RestLeft.TotalSeconds / total);
            if (prog > 0.001f)
                using (Pen p = new Pen(Color.FromArgb(220, cream), 3))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawArc(p, ring, -90, 360f * prog);
                }

            Theme.Center(g, Theme.Clock(app.RestLeft), Theme.Num(62), cream, new RectangleF(cx - 150, cy - 50, 300, 80));
            Theme.Center(g, cyc < 4 ? "慢慢吸气…" : "慢慢呼气…", Theme.Cn(15, false), Theme.A(cream, 160), new RectangleF(cx - 150, cy + 30, 300, 26));

            // 小贴士，每 15 秒换一条，淡入淡出
            double per = 15.0;
            int idx = ((int)(el / per) + tipOffset) % Tips.Length;
            double ph = el % per;
            float ta = (float)Math.Min(1, Math.Min(ph / 0.8, (per - ph) / 0.8));
            Theme.Center(g, Tips[idx], Theme.Cn(20, false), Theme.A(cream, (int)(235 * ta)), new RectangleF(0, cy + 166, LW, 36));

            GhostButton(g, btnPause, "暂停一下", hoverBtn == "pause");
            GhostButton(g, btnLater, "稍后 " + App.PostponeMinutes + " 分钟", hoverBtn == "later");
            GhostButton(g, btnSkip, "跳过这次", hoverBtn == "skip");
        }

        void GhostButton(Graphics g, RectangleF r, string text, bool hot)
        {
            if (hot) Theme.FillRound(g, Color.FromArgb(34, Theme.Cream), r, 22);
            Theme.DrawRound(g, Color.FromArgb(hot ? 150 : 80, Theme.Cream), 1.2f, r, 22);
            Theme.Center(g, text, Theme.Cn(15, false), Color.FromArgb(hot ? 240 : 190, Theme.Cream), r);
        }

        string HitBtn(Point p)
        {
            if (!IsPrimary) return null;
            PointF l = new PointF(p.X / T, p.Y / T);
            if (btnPause.Contains(l)) return "pause";
            if (btnLater.Contains(l)) return "later";
            if (btnSkip.Contains(l)) return "skip";
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string h = HitBtn(e.Location);
            Cursor = h != null ? Cursors.Hand : Cursors.Default;
            if (h != hoverBtn)
            {
                hoverBtn = h;
                RectangleF u = RectangleF.Union(btnPause, btnSkip);
                u.Inflate(4, 4);
                Invalidate(Px(u));
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (closing || e.Button != MouseButtons.Left) return;
            string h = HitBtn(e.Location);
            if (h == "pause") app.PauseRest();
            else if (h == "later") app.Postpone();
            else if (h == "skip") app.SkipRest();
        }
    }
}
