using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Win32;
using System.Windows.Forms;

namespace EyeCare
{
    class Settings
    {
        public int WorkMin = 20;
        public int RestMin = 5;
        public bool Sound = true;
        public bool AutoStart = true;
        public string CountDate = "";
        public int Count = 0;
        public bool TrayHintShown = false;

        static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "护眼时钟"); }
        }
        static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                Dictionary<string, string> d = new Dictionary<string, string>();
                foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                }
                s.WorkMin = Clamp(Int(d, "WorkMin", 20), 5, 120);
                s.RestMin = Clamp(Int(d, "RestMin", 5), 1, 30);
                s.Sound = Int(d, "Sound", 1) != 0;
                s.AutoStart = Int(d, "AutoStart", 1) != 0;
                s.Count = Int(d, "Count", 0);
                s.TrayHintShown = Int(d, "TrayHintShown", 0) != 0;
                string v;
                if (d.TryGetValue("CountDate", out v)) s.CountDate = v;
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("WorkMin=" + WorkMin);
                sb.AppendLine("RestMin=" + RestMin);
                sb.AppendLine("Sound=" + (Sound ? 1 : 0));
                sb.AppendLine("AutoStart=" + (AutoStart ? 1 : 0));
                sb.AppendLine("CountDate=" + CountDate);
                sb.AppendLine("Count=" + Count);
                sb.AppendLine("TrayHintShown=" + (TrayHintShown ? 1 : 0));
                File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        public int TodayCount
        {
            get { return CountDate == Today ? Count : 0; }
        }

        public void AddRest()
        {
            if (CountDate != Today) { CountDate = Today; Count = 0; }
            Count++;
            Save();
        }

        static string Today { get { return DateTime.Now.ToString("yyyy-MM-dd"); } }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "护眼时钟";

        public void ApplyAutoStart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    if (AutoStart) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\" /tray");
                    else if (k.GetValue(RunName) != null) k.DeleteValue(RunName, false);
                }
            }
            catch { }
        }

        static int Int(Dictionary<string, string> d, string k, int def)
        {
            string v; int r;
            if (d.TryGetValue(k, out v) && int.TryParse(v, out r)) return r;
            return def;
        }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }
    }
}
