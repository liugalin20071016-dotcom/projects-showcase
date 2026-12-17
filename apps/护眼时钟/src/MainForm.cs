using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace EyeCare
{
    class MainForm : LayeredForm
    {
        readonly App app;
        const int W = 340, H = 534;
        bool placed;

        public MainForm(App app) : base(W, H, 18)
        {
            this.app = app;
            Text = "护眼时钟";
            ShowInTaskbar = true;
            Icon = IconArt.MakeIcon(32);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= 0x20000 | 0x80000; // 最小化框 + 系统菜单：任务栏点击可以最小化/还原
                return cp;
            }
        }

        public void PlaceDefault()
        {
            if (placed) return;
            placed = true;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + Math.Max(0, (wa.Height - Height) / 2));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !app.Exiting)
            {
                e.Cancel = true;
                app.HideMain();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Normal) Redraw();
        }

        protected override void Render(Graphics g)
        {
            RectangleF card = new RectangleF(0, 0, W, H);
            Theme.Shadow(g, card, 18, M - 2, 26);
            Theme.FillRound(g, Theme.Card, card, 18);

            // ---- 标题栏 ----
            IconArt.Draw(g, new RectangleF(22, 19, 24, 24));
            Theme.Text(g, "护眼时钟", Theme.Cn(15, true), Theme.Ink, new RectangleF(54, 16, 150, 30), StringAlignment.Near, StringAlignment.Center);
            TitleButton(g, "min", new RectangleF(W - 74, 17, 28, 28), false, delegate { WindowState = FormWindowState.Minimized; });
            TitleButton(g, "close", new RectangleF(W - 42, 17, 28, 28), true, delegate { app.HideMain(); });

            // ---- 状态 ----
            Phase ph = app.Phase;
            string pill, big, sub;
            float progress;
            Color accent, tint, ink;
            if (ph == Phase.Work)
            {
                pill = "正在用眼"; accent = Theme.Sage; tint = Theme.SageTint; ink = Theme.SageDark;
                big = Theme.Clock(app.WorkLeft);
                sub = "后提醒您休息";
                if (app.InCountdown) pill = "马上休息";
                progress = (float)(app.WorkLeft.TotalSeconds / app.WorkTotal.TotalSeconds);
            }
            else if (ph == Phase.RestPaused)
            {
                pill = "休息暂停"; accent = Theme.Amber; tint = Theme.AmberTint; ink = Theme.Amber;
                big = Theme.Clock(app.RestLeft);
                sub = "忙完了点「继续休息」";
                progress = (float)(app.RestLeft.TotalSeconds / Math.Max(1, app.RestTotal.TotalSeconds));
            }
            else if (ph == Phase.Paused)
            {
                pill = "已暂停"; accent = Theme.Amber; tint = Theme.AmberTint; ink = Theme.Amber;
                big = Theme.Clock(app.WorkLeft);
                int m = (int)Math.Ceiling(app.PauseLeft.TotalSeconds / Program.MinuteSeconds);
                sub = m + " 分钟后自动继续";
                progress = (float)(app.WorkLeft.TotalSeconds / app.WorkTotal.TotalSeconds);
            }
            else
            {
                pill = "休息中"; accent = Theme.Sage; tint = Theme.SageTint; ink = Theme.SageDark;
                big = Theme.Clock(app.RestLeft); sub = "看看远处吧";
                progress = (float)(app.RestLeft.TotalSeconds / Math.Max(1, app.RestTotal.TotalSeconds));
            }

            Font pf = Theme.Cn(12.5f, false);
            SizeF ps = g.MeasureString(pill, pf);
            float pw = ps.Width + 30;
            RectangleF pr = new RectangleF((W - pw) / 2, 60, pw, 26);
            Theme.FillRound(g, tint, pr, 13);
            using (SolidBrush b = new SolidBrush(accent)) g.FillEllipse(b, pr.X + 11, pr.Y + 10, 6, 6);
            Theme.Text(g, pill, pf, ink, new RectangleF(pr.X + 21, pr.Y, pr.Width - 21, pr.Height), StringAlignment.Near, StringAlignment.Center);

            // ---- 圆环 ----
            float cx = W / 2f, cy = 190, r = 82, sw = 11;
            RectangleF ring = new RectangleF(cx - r, cy - r, r * 2, r * 2);
            using (Pen p = new Pen(Theme.Track, sw)) g.DrawEllipse(p, ring);
            if (progress > 0.002f)
            {
                if (progress > 1) progress = 1;
                using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(ring.X - sw, ring.Y - sw, ring.Width + sw * 2, ring.Height + sw * 2),
                    Theme.Mix(accent, Color.White, 0.35f), accent, 90f))
                using (Pen p = new Pen(lb, sw))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawArc(p, ring, -90, 360f * progress);
                }
            }
            Theme.Center(g, big, Theme.Num(46), Theme.Ink, new RectangleF(cx - 100, cy - 44, 200, 64));
            Theme.Center(g, sub, Theme.Cn(13, false), Theme.Sub, new RectangleF(cx - 100, cy + 18, 200, 24));

            // ---- 两个大按钮 ----
            RectangleF b1 = new RectangleF(22, 296, 143, 44);
            RectangleF b2 = new RectangleF(175, 296, 143, 44);
            if (ph == Phase.Rest)
            {
                Theme.FillRound(g, Theme.SageSoft, b1, 14);
                Theme.Center(g, "正在休息…", Theme.Cn(15, true), Color.White, b1);
            }
            else
            {
                Color c = pressed == "rest" ? Theme.Mix(Theme.SageDark, Color.Black, 0.12f) : hover == "rest" ? Theme.SageDark : Theme.Sage;
                Theme.FillRound(g, c, b1, 14);
                Theme.Center(g, ph == Phase.RestPaused ? "继续休息" : "现在休息", Theme.Cn(15, true), Color.White, b1);
                AddHot("rest", b1, delegate { app.StartRest(); });
            }
            string t2 = ph == Phase.Work ? "暂停 1 小时" : ph == Phase.Paused ? "继续计时" : "跳过这次";
            Color c2 = pressed == "pause" ? Theme.Mix(Theme.Line, Color.Black, 0.05f) : hover == "pause" ? Theme.Line : Theme.Panel;
            Theme.FillRound(g, c2, b2, 14);
            Theme.Center(g, t2, Theme.Cn(15, false), Theme.Ink, b2);
            AddHot("pause", b2, delegate { app.TogglePause(); });

            // ---- 设置面板 ----
            RectangleF panel = new RectangleF(14, 358, W - 28, 140);
            Theme.FillRound(g, Theme.Panel, panel, 16);
            float rx = 32, rw = W - 64, rh = 35, y0 = panel.Y;
            for (int i = 1; i < 4; i++)
                using (Pen p = new Pen(Theme.Line, 1)) g.DrawLine(p, rx, y0 + rh * i, rx + rw, y0 + rh * i);

            Stepper(g, 0, y0, "每次用眼", app.Cfg.WorkMin, 5, 120, 5);
            Stepper(g, 1, y0 + rh, "每次休息", app.Cfg.RestMin, 1, 30, 1);
            Toggle(g, "sound", y0 + rh * 2, "提示音", app.Cfg.Sound, delegate { app.ToggleSound(); });
            Toggle(g, "auto", y0 + rh * 3, "开机自动启动", app.Cfg.AutoStart, delegate { app.ToggleAutoStart(); });

            // ---- 底部 ----
            int n = app.Cfg.TodayCount;
            string foot = n > 0 ? "今天已经好好休息了 " + n + " 次，眼睛说谢谢您" : "看一会儿屏幕，就让眼睛歇一歇";
            Theme.Center(g, foot, Theme.Cn(12, false), Theme.Sub, new RectangleF(0, 502, W, 22));
        }

        void TitleButton(Graphics g, string id, RectangleF r, bool isClose, MethodInvoker act)
        {
            if (hover == id) Theme.FillRound(g, Theme.Panel, r, 14);
            Color c = hover == id ? Theme.Ink : Theme.Sub;
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            using (Pen p = new Pen(c, 1.6f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                if (isClose)
                {
                    g.DrawLine(p, cx - 5, cy - 5, cx + 5, cy + 5);
                    g.DrawLine(p, cx + 5, cy - 5, cx - 5, cy + 5);
                }
                else g.DrawLine(p, cx - 6, cy, cx + 6, cy);
            }
            AddHot(id, r, act);
        }

        void Stepper(Graphics g, int which, float y, string label, int value, int lo, int hi, int step)
        {
            const float rh = 35;
            Theme.Text(g, label, Theme.Cn(14, false), Theme.Ink, new RectangleF(32, y, 140, rh), StringAlignment.Near, StringAlignment.Center);
            float right = W - 32;
            RectangleF plus = new RectangleF(right - 24, y + (rh - 24) / 2, 24, 24);
            RectangleF minus = new RectangleF(right - 24 - 24 - 66, plus.Y, 24, 24);
            RectangleF val = new RectangleF(minus.Right, y, 66, rh);
            Theme.Center(g, value + " 分钟", Theme.Cn(14, false), Theme.Ink, val);
            string idM = "m" + which, idP = "p" + which;
            RoundGlyph(g, idM, minus, false, value > lo);
            RoundGlyph(g, idP, plus, true, value < hi);
            if (which == 0)
            {
                if (value > lo) AddHot(idM, Inflate(minus), delegate { app.ChangeWork(-step); });
                if (value < hi) AddHot(idP, Inflate(plus), delegate { app.ChangeWork(step); });
            }
            else
            {
                if (value > lo) AddHot(idM, Inflate(minus), delegate { app.ChangeRest(-step); });
                if (value < hi) AddHot(idP, Inflate(plus), delegate { app.ChangeRest(step); });
            }
        }

        static RectangleF Inflate(RectangleF r) { r.Inflate(5, 5); return r; }

        void RoundGlyph(Graphics g, string id, RectangleF r, bool plus, bool enabled)
        {
            Color fill = !enabled ? Theme.Panel : (hover == id ? Theme.SageTint : Theme.Card);
            using (SolidBrush b = new SolidBrush(fill)) g.FillEllipse(b, r);
            using (Pen p = new Pen(enabled ? (hover == id ? Theme.SageSoft : Theme.Line) : Theme.Line, 1)) g.DrawEllipse(p, r);
            Color c = enabled ? (hover == id ? Theme.SageDark : Theme.Ink) : Theme.Faint;
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            using (Pen p = new Pen(c, 1.6f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawLine(p, cx - 5, cy, cx + 5, cy);
                if (plus) g.DrawLine(p, cx, cy - 5, cx, cy + 5);
            }
        }

        void Toggle(Graphics g, string id, float y, string label, bool on, MethodInvoker act)
        {
            const float rh = 35;
            Theme.Text(g, label, Theme.Cn(14, false), Theme.Ink, new RectangleF(32, y, 180, rh), StringAlignment.Near, StringAlignment.Center);
            RectangleF tr = new RectangleF(W - 32 - 42, y + (rh - 24) / 2, 42, 24);
            Color track = on ? (hover == id ? Theme.SageDark : Theme.Sage) : (hover == id ? Color.FromArgb(0xC8, 0xC2, 0xB6) : Color.FromArgb(0xD8, 0xD3, 0xC9));
            Theme.FillRound(g, track, tr, 12);
            float kx = on ? tr.Right - 22 : tr.X + 2;
            RectangleF knob = new RectangleF(kx, tr.Y + 2, 20, 20);
            RectangleF sh = knob; sh.Offset(0, 1);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(40, 0, 0, 0))) g.FillEllipse(b, sh);
            using (SolidBrush b = new SolidBrush(Color.White)) g.FillEllipse(b, knob);
            AddHot(id, new RectangleF(24, y + 2, W - 48, rh - 4), act);
        }
    }
}
