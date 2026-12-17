using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace EyeCare
{
    enum Phase { Work, Rest, RestPaused, Paused }

    /// <summary>程序的“大脑”：计时、状态切换、托盘图标。</summary>
    class App : ApplicationContext
    {
        public readonly Settings Cfg;
        public Phase Phase = Phase.Work;

        DateTime workEnd, restStart, restEnd, pauseEnd, lastTick;
        TimeSpan pausedLeft, restPausedLeft, restTotal;
        DateTime? lockedAt;

        readonly MainForm main;
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer timer;
        readonly List<RestOverlay> overlays = new List<RestOverlay>();
        ToolStripMenuItem miPause, miRest;
        Toast toast;
        PromptCard card;
        bool exiting;
        public bool Exiting { get { return exiting; } }

        public const int PauseMinutes = 60;      // 主界面“暂停 1 小时”
        public const int PostponeMinutes = 5;    // 休息画面“稍后 5 分钟”
        public const int CountdownSeconds = 30;  // 休息前右下角倒计时

        public App(bool startInTray)
        {
            Cfg = Settings.Load();
            Cfg.ApplyAutoStart();

            main = new MainForm(this);
            IntPtr force = main.Handle; // 先建好窗口句柄，方便跨线程唤起

            tray = new NotifyIcon();
            tray.Icon = IconArt.MakeIcon(SystemInformation.SmallIconSize.Width);
            tray.Text = "护眼时钟";
            tray.ContextMenuStrip = BuildMenu();
            tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowMain(); };
            tray.Visible = true;

            ResetWork();
            lastTick = DateTime.Now;

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 250;
            timer.Tick += delegate
            {
                try { Tick(); }
                catch (Exception ex) { Log("TICK ERROR " + ex); }
            };
            timer.Start();

            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPower;

            // 再次双击 exe 时，唤起已经在运行的窗口
            EventWaitHandle showEvt = new EventWaitHandle(false, EventResetMode.AutoReset, "HuYanShiZhong_Show");
            Thread th = new Thread(delegate()
            {
                while (true)
                {
                    showEvt.WaitOne();
                    try { main.BeginInvoke((MethodInvoker)ShowMain); } catch { }
                }
            });
            th.IsBackground = true;
            th.Start();

            UpdateTray();
            if (!startInTray) ShowMain();
        }

        static TimeSpan Min(double m) { return TimeSpan.FromSeconds(m * Program.MinuteSeconds); }

        public static void Log(string s)
        {
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "护眼时钟.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s + Environment.NewLine);
            }
            catch { }
        }

        // ---------------- 状态 ----------------
        public TimeSpan WorkTotal { get { return Min(Cfg.WorkMin); } }
        public TimeSpan RestTotal { get { return restTotal; } }

        static TimeSpan Pos(TimeSpan t) { return t < TimeSpan.Zero ? TimeSpan.Zero : t; }

        public TimeSpan WorkLeft
        {
            get { return Phase == Phase.Paused ? pausedLeft : Pos(workEnd - DateTime.Now); }
        }
        public TimeSpan RestLeft
        {
            get { return Phase == Phase.RestPaused ? restPausedLeft : Pos(restEnd - DateTime.Now); }
        }
        public TimeSpan PauseLeft { get { return Pos(pauseEnd - DateTime.Now); } }
        public bool InCountdown { get { return Phase == Phase.Work && WorkLeft.TotalSeconds <= CountdownSeconds; } }

        void ResetWork()
        {
            Phase = Phase.Work;
            workEnd = DateTime.Now + WorkTotal;
        }

        void Tick()
        {
            DateTime now = DateTime.Now;
            // 电脑睡眠/休眠回来（时间突然跳了好几分钟），视为已经休息过
            if ((now - lastTick).TotalSeconds > 120 && Phase == Phase.Work) ResetWork();
            lastTick = now;

            switch (Phase)
            {
                case Phase.Work:
                    TimeSpan left = workEnd - now;
                    if (left <= TimeSpan.Zero)
                    {
                        if (lockedAt.HasValue) ResetWork(); // 人不在电脑前，就当休息过了
                        else StartRest();
                    }
                    else if (left.TotalSeconds <= CountdownSeconds && !lockedAt.HasValue && WorkTotal.TotalSeconds > CountdownSeconds * 1.5)
                        ShowCard(PromptCard.Mode.Countdown);
                    break;
                case Phase.Rest:
                    if (now >= restEnd) EndRest(true);
                    break;
                case Phase.Paused:
                    if (now >= pauseEnd) Resume();
                    break;
            }
            if (card != null && !card.IsDisposed) card.Redraw();
            UpdateTray();
            main.Redraw();
        }

        // ---------------- 休息 ----------------
        public void StartRest()
        {
            if (Phase == Phase.Rest) return;
            if (Phase == Phase.RestPaused) { ResumeRest(); return; }
            restTotal = Min(Cfg.RestMin);
            BeginRest(restTotal);
            if (Cfg.Sound) Chime.RestStart();
        }

        void BeginRest(TimeSpan length)
        {
            CloseToast();
            CloseCard();
            Phase = Phase.Rest;
            restStart = DateTime.Now;
            restEnd = restStart + length;

            // 休息画面不抢输入焦点：正在输入框里打的字不会丢
            Screen[] screens = Screen.AllScreens;
            foreach (Screen s in screens)
            {
                RestOverlay o = new RestOverlay(this, s, s.Primary || screens.Length == 1);
                overlays.Add(o);
                o.Show();
            }
            Refresh();
        }

        void CloseOverlays()
        {
            foreach (RestOverlay o in overlays) o.FadeClose();
            overlays.Clear();
        }

        void EndRest(bool completed)
        {
            CloseOverlays();
            CloseCard();
            ResetWork();
            if (completed)
            {
                Cfg.AddRest();
                if (Cfg.Sound) Chime.RestEnd();
                ShowToast("休息好啦", "眼睛舒服一点了吗？继续加油");
            }
            Refresh();
        }

        /// <summary>休息中“暂停一下”：收起休息画面，剩余时间冻结，右下角可随时继续。</summary>
        public void PauseRest()
        {
            if (Phase != Phase.Rest) return;
            restPausedLeft = RestLeft;
            if (restPausedLeft.TotalSeconds < 1) { EndRest(true); return; }
            CloseOverlays();
            Phase = Phase.RestPaused; // 不倒计时，等点“继续休息”
            ShowCard(PromptCard.Mode.RestPaused);
            Refresh();
        }

        public void ResumeRest()
        {
            if (Phase != Phase.RestPaused) return;
            BeginRest(restPausedLeft);
        }

        public void Postpone()
        {
            CloseOverlays();
            CloseCard();
            Phase = Phase.Work;
            workEnd = DateTime.Now + Min(PostponeMinutes);
            Refresh();
        }

        public void SkipRest()
        {
            if (Phase != Phase.Rest && Phase != Phase.RestPaused) return;
            EndRest(false);
        }

        // ---------------- 暂停 1 小时 ----------------
        public void TogglePause()
        {
            if (Phase == Phase.Work)
            {
                pausedLeft = WorkLeft;
                if (pausedLeft.TotalSeconds <= CountdownSeconds) pausedLeft = TimeSpan.FromSeconds(CountdownSeconds + 1);
                pauseEnd = DateTime.Now + Min(PauseMinutes);
                Phase = Phase.Paused;
                CloseToast();
                CloseCard();
            }
            else if (Phase == Phase.Paused) Resume();
            else if (Phase == Phase.Rest || Phase == Phase.RestPaused) SkipRest();
            Refresh();
        }

        void Resume()
        {
            Phase = Phase.Work;
            workEnd = DateTime.Now + pausedLeft;
            Refresh();
        }

        // ---------------- 设置 ----------------
        public void ChangeWork(int delta)
        {
            int v = Math.Max(5, Math.Min(120, Cfg.WorkMin + delta));
            if (v == Cfg.WorkMin) return;
            Cfg.WorkMin = v; Cfg.Save();
            if (Phase == Phase.Work) { ResetWork(); CloseCard(); }
            else if (Phase == Phase.Paused) pausedLeft = WorkTotal;
            Refresh();
        }

        public void ChangeRest(int delta)
        {
            int v = Math.Max(1, Math.Min(30, Cfg.RestMin + delta));
            if (v == Cfg.RestMin) return;
            Cfg.RestMin = v; Cfg.Save();
            Refresh();
        }

        public void ToggleSound()
        {
            Cfg.Sound = !Cfg.Sound; Cfg.Save();
            if (Cfg.Sound) Chime.RestEnd();
            Refresh();
        }

        public void ToggleAutoStart()
        {
            Cfg.AutoStart = !Cfg.AutoStart; Cfg.Save(); Cfg.ApplyAutoStart();
            Refresh();
        }

        // ---------------- 窗口 / 托盘 ----------------
        public void ShowMain()
        {
            if (exiting) return;
            if (!main.Visible)
            {
                main.PlaceDefault();
                main.Show();
            }
            if (main.WindowState == FormWindowState.Minimized) main.WindowState = FormWindowState.Normal;
            main.Redraw();
            main.Activate();
        }

        public void HideMain()
        {
            main.Hide();
            if (!Cfg.TrayHintShown)
            {
                Cfg.TrayHintShown = true; Cfg.Save();
                ShowToast("护眼时钟还在继续工作", "右下角的数字就是还有几分钟休息");
            }
        }

        void ShowToast(string title, string body)
        {
            CloseToast();
            toast = new Toast(title, body);
            toast.Popup();
        }

        void CloseToast()
        {
            if (toast != null && !toast.IsDisposed) toast.Close();
            toast = null;
        }

        void ShowCard(PromptCard.Mode mode)
        {
            if (card != null && !card.IsDisposed && card.CardMode == mode) return;
            CloseCard();
            CloseToast();
            card = new PromptCard(this, mode);
            card.Popup();
        }

        void CloseCard()
        {
            if (card != null && !card.IsDisposed) card.Close();
            card = null;
        }

        void Refresh()
        {
            UpdateTray();
            if (miPause != null)
            {
                bool resting = Phase == Phase.Rest || Phase == Phase.RestPaused;
                miPause.Text = Phase == Phase.Paused ? "继续计时" : "暂停 1 小时";
                miPause.Enabled = !resting;
                miRest.Text = Phase == Phase.RestPaused ? "继续休息" : "现在休息";
                miRest.Enabled = Phase != Phase.Rest;
            }
            if (card != null && !card.IsDisposed) card.Redraw();
            main.Redraw();
        }

        string lastTrayText;
        void UpdateTray()
        {
            string t;
            if (Phase == Phase.Work)
            {
                int m = (int)Math.Ceiling(WorkLeft.TotalSeconds / Program.MinuteSeconds);
                t = "护眼时钟 · " + Math.Max(1, m) + " 分钟后休息";
            }
            else if (Phase == Phase.Rest) t = "护眼时钟 · 正在休息";
            else if (Phase == Phase.RestPaused) t = "护眼时钟 · 休息暂停中";
            else t = "护眼时钟 · 已暂停";
            if (t != lastTrayText) { lastTrayText = t; tray.Text = t; }
            UpdateTrayIcon();
        }

        // 托盘图标直接显示还剩几分钟，扫一眼右下角就知道
        string trayKey;
        IntPtr trayHicon = IntPtr.Zero;
        void UpdateTrayIcon()
        {
            string key; Color bg = Theme.Sage;
            if (Phase == Phase.Work)
            {
                int m = (int)Math.Ceiling(WorkLeft.TotalSeconds / Program.MinuteSeconds);
                if (m < 1) m = 1;
                key = m > 99 ? (m + 59) / 60 + "h" : m.ToString();
            }
            else if (Phase == Phase.Paused || Phase == Phase.RestPaused) { key = "II"; bg = Theme.Amber; }
            else key = "eye";
            if (key == trayKey) return;
            trayKey = key;

            int size = SystemInformation.SmallIconSize.Width;
            IntPtr h = key == "eye" ? IconArt.TrayEye(size) : IconArt.TrayNumber(size, key, bg);
            Icon old = tray.Icon;
            tray.Icon = Icon.FromHandle(h);
            if (trayHicon != IntPtr.Zero) IconArt.DestroyIcon(trayHicon);
            trayHicon = h;
            if (old != null) old.Dispose();
        }

        ContextMenuStrip BuildMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Font = new Font("Microsoft YaHei", 9.5f);
            m.Renderer = new MenuRenderer();
            m.ShowImageMargin = false;
            ToolStripMenuItem open = new ToolStripMenuItem("打开护眼时钟");
            open.Font = new Font("Microsoft YaHei", 9.5f, FontStyle.Bold);
            open.Click += delegate { ShowMain(); };
            miRest = new ToolStripMenuItem("现在休息");
            miRest.Click += delegate { StartRest(); };
            miPause = new ToolStripMenuItem("暂停 1 小时");
            miPause.Click += delegate { TogglePause(); };
            ToolStripMenuItem quit = new ToolStripMenuItem("退出");
            quit.Click += delegate { Exit(); };
            m.Items.Add(open);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(miRest);
            m.Items.Add(miPause);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(quit);
            foreach (ToolStripItem it in m.Items) it.Padding = new Padding(6, 4, 18, 4);
            return m;
        }

        public void Exit()
        {
            exiting = true;
            timer.Stop();
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPower;
            foreach (RestOverlay o in overlays) o.ForceClose();
            overlays.Clear();
            CloseToast();
            CloseCard();
            tray.Visible = false;
            tray.Dispose();
            main.Close();
            ExitThread();
        }

        // ---------------- 锁屏 / 睡眠 ----------------
        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            SessionSwitchReason r = e.Reason;
            try { main.BeginInvoke((MethodInvoker)delegate { HandleSession(r); }); } catch { }
        }

        void HandleSession(SessionSwitchReason r)
        {
            if (r == SessionSwitchReason.SessionLock || r == SessionSwitchReason.ConsoleDisconnect)
            {
                lockedAt = DateTime.Now;
                if (Phase == Phase.Work) CloseCard();
            }
            else if (r == SessionSwitchReason.SessionUnlock || r == SessionSwitchReason.ConsoleConnect)
            {
                if (lockedAt.HasValue && DateTime.Now - lockedAt.Value >= Min(Cfg.RestMin))
                {
                    // 离开电脑超过一次休息的时长，重新开始计时
                    if (Phase == Phase.Work) ResetWork();
                    else if (Phase == Phase.Rest || Phase == Phase.RestPaused) EndRest(false);
                }
                lockedAt = null;
                Refresh();
            }
        }

        void OnPower(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume) return;
            try
            {
                main.BeginInvoke((MethodInvoker)delegate
                {
                    if (Phase == Phase.Work) { ResetWork(); CloseCard(); }
                    else if (Phase == Phase.Rest || Phase == Phase.RestPaused) EndRest(false);
                    lastTick = DateTime.Now;
                    Refresh();
                });
            }
            catch { }
        }
    }

    class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Ink : Theme.Faint;
            base.OnRenderItemText(e);
        }
    }

    class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
        public override Color MenuBorder { get { return Theme.Line; } }
        public override Color MenuItemBorder { get { return Theme.SageTint; } }
        public override Color MenuItemSelected { get { return Theme.SageTint; } }
        public override Color SeparatorDark { get { return Theme.Line; } }
        public override Color SeparatorLight { get { return Theme.Card; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
    }
}
