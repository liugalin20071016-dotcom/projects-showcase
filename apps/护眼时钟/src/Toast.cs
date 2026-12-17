using System;
using System.Drawing;
using System.Windows.Forms;

namespace EyeCare
{
    /// <summary>右下角的小提示卡片，淡入淡出，点一下就消失。</summary>
    class Toast : LayeredForm
    {
        readonly string title, body;
        readonly Timer timer;
        int frame;
        const int W = 300, H = 78;
        const int FadeFrames = 10, HoldFrames = 230; // 30ms 一帧，约 7 秒

        public Toast(string title, string body) : base(W, H, 14)
        {
            this.title = title; this.body = body;
            TopMost = true;
            Alpha = 0;
            timer = new Timer();
            timer.Interval = 30;
            timer.Tick += delegate { Step(); };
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
        protected override void OnBackgroundClick() { frame = Math.Max(frame, FadeFrames + HoldFrames); }

        public void Popup()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 4, wa.Bottom - Height - 4);
            Show();
            timer.Start();
        }

        void Step()
        {
            frame++;
            int a;
            if (frame <= FadeFrames) a = 255 * frame / FadeFrames;
            else if (frame <= FadeFrames + HoldFrames) a = 255;
            else a = 255 - 255 * (frame - FadeFrames - HoldFrames) / FadeFrames;
            if (a <= 0) { timer.Stop(); Close(); return; }
            Alpha = (byte)Math.Min(255, a);
            Redraw();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Stop();
            timer.Dispose();
            base.OnFormClosed(e);
        }

        protected override void Render(Graphics g)
        {
            RectangleF card = new RectangleF(0, 0, W, H);
            Theme.Shadow(g, card, 16, M - 2, 30);
            Theme.FillRound(g, Theme.Card, card, 16);
            IconArt.Draw(g, new RectangleF(18, 19, 40, 40));
            Theme.Text(g, title, Theme.Cn(15, true), Theme.Ink, new RectangleF(72, 14, W - 84, 26), StringAlignment.Near, StringAlignment.Center);
            Theme.Text(g, body, Theme.Cn(12.5f, false), Theme.Sub, new RectangleF(72, 40, W - 84, 22), StringAlignment.Near, StringAlignment.Center);
        }
    }
}
