using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace EyeCare
{
    static class Program
    {
        /// <summary>1 “分钟” 等于多少秒。/fast 测试模式下为 3 秒。</summary>
        public static int MinuteSeconds = 60;

        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            bool tray = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--export-icon" && i + 1 < args.Length) { IconArt.ExportIco(args[i + 1]); return; }
                if (a == "--tray-preview" && i + 1 < args.Length) { IconArt.TrayPreview(args[i + 1]); return; }
                if (a == "/tray") tray = true;
                if (a == "/fast") MinuteSeconds = 3;
            }

            bool created;
            Mutex mutex = new Mutex(true, "HuYanShiZhong_SingleInstance", out created);
            if (!created)
            {
                try { EventWaitHandle.OpenExisting("HuYanShiZhong_Show").Set(); }
                catch { }
                return;
            }

            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                Theme.Dpi = g.DpiX / 96f;

            App app = new App(tray);
            Application.Run(app);
            GC.KeepAlive(mutex);
        }
    }
}
