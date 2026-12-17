using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace EyeCare
{
    /// <summary>
    /// 右下角常驻小卡片（不抢焦点、总在最前）：
    ///  · Countdown：休息前 30 秒倒计时，点一下马上休息
    ///  · RestPaused：休息暂停中，点一下继续休息
    /// </summary>
    class PromptCard : LayeredForm
    {
        public enum Mode { Countdown, RestPaused }

        readonly App app;
        public readonly Mode CardMode;
        readonly Timer fade;
        const int W = 316, H = 84;

        public PromptCard(App app, Mode mode) : base(W, H, 14)
        {
            this.app = app;
            CardMode = mode;
            TopMost = true;
            Alpha = 0;
            fade = new Timer();
            fade.Interval = 30;
            fade.Tick += delegate
            {
                int a = Alpha + 32;
                if (a >= 255) { a = 255; fade.Stop(); }
                Alpha = (byte)a;
                Redraw();
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x8; // TOOLWINDOW | NOACTIVATE | TOPMOST
                return cp;
            }
        }

        protected override bool Draggable { get { return false; } }

        public void Popup()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 4, wa.Bottom - Height - 4);
            Show();
            fade.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            fade.Stop();
            fade.Dispose();
            base.OnFormClosed(e);
        }

        protected override void Render(Graphics g)
        {
            RectangleF card = new RectangleF(0, 0, W, H);
            Theme.Shadow(g, card, 18, M - 2, 30);
            bool hot = hover == "card";
            Theme.FillRound(g, hot ? Color.FromArgb(0xF3, 0xF7, 0xF4) : Theme.Card, card, 18);

            float cx = 44, cy = H / 2f, r = 23;
            RectangleF ring = new RectangleF(cx - r, cy - r, r * 2, r * 2);
            string title, sub, center;
            Color accent;
            float prog;

            if (CardMode == Mode.Countdown)
            {
                double s = app.WorkLeft.TotalSeconds;
                accent = Theme.Sage;
                prog = (float)(s / App.CountdownSeconds);
                center = ((int)Math.Ceiling(s)).ToString();
                title = "马上要休息眼睛啦";
                sub = hot ? "点一下，现在就开始休息" : "点这里可以提前开始休息";
            }
            else
            {
                accent = Theme.Amber;
                prog = 1f;
                center = null;
                title = "休息暂停中 · 还剩 " + Theme.Clock(app.RestLeft);
                sub = hot ? "点一下，继续休息" : "忙完了点这里继续休息";
            }

            using (Pen p = new Pen(Theme.Track, 4)) g.DrawEllipse(p, ring);
            if (prog > 0.002f)
                using (Pen p = new Pen(accent, 4))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawArc(p, ring, -90, 360f * Math.Min(1f, prog));
                }
            if (center != null)
                Theme.Center(g, center, Theme.Num(22), Theme.Ink, new RectangleF(cx - 24, cy - 15, 48, 30));
            else
                using (SolidBrush b = new SolidBrush(accent))
                {
                    Theme.FillRound(g, b, new RectangleF(cx - 7, cy - 8, 5, 16), 2);
                    Theme.FillRound(g, b, new RectangleF(cx + 2, cy - 8, 5, 16), 2);
                }

            Theme.Text(g, title, Theme.Cn(15, true), Theme.Ink, new RectangleF(80, 15, W - 92, 28), StringAlignment.Near, StringAlignment.Center);
            Theme.Text(g, sub, Theme.Cn(12.5f, false), hot ? Theme.SageDark : Theme.Sub, new RectangleF(80, 42, W - 92, 24), StringAlignment.Near, StringAlignment.Center);

            AddHot("card", card, delegate
            {
                if (CardMode == Mode.Countdown) app.StartRest();
                else app.ResumeRest();
            });
        }
    }
}
