// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using System.Text;
using TswEbula.Core;
using TswEbula.Live;
using TswEbula.UI;

namespace TswEbula;

static class App
{
    public static int Run(Settings settings, string[] args)
    {
        int di = Array.IndexOf(args, "--datadir");
        if (di >= 0 && di + 1 < args.Length) settings.DataDir = args[di + 1];

        if (args.Contains("--probe"))
        {
            var outFile = args.SkipWhile(a => a != "--probe").Skip(1).FirstOrDefault() ?? Path.Combine(AppContext.BaseDirectory, "接口探针.txt");
            TswClient.Probe(settings, outFile).GetAwaiter().GetResult();
            return 0;
        }
        if (args.Contains("--version"))
        {
            var asm = typeof(App).Assembly;
            var info = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false).Cast<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "SourceFingerprint")?.Value;
            var outFile = args.SkipWhile(a => a != "--version").Skip(1).FirstOrDefault() ?? Path.Combine(AppContext.BaseDirectory, "版本.txt");
            File.WriteAllText(outFile, $"TSW 路书 {asm.GetName().Version?.ToString(3)}\nCopyright (C) 2026 Galin\nLicense: GPL-3.0-or-later\nBuild: {info}\n", new UTF8Encoding(true));
            return 0;
        }
        if (args.Contains("--steamtest"))
        {
            // 自检：只读真实配置，在内存里做「去掉 / 加回 / 删行后插入」三种改法，结果写到文件；不改 Steam 的任何文件
            var outFile = args.SkipWhile(a => a != "--steamtest").Skip(1).FirstOrDefault() ?? Path.Combine(AppContext.BaseDirectory, "Steam启动项自检.txt");
            var st = SteamLaunch.Check();
            var sb = new StringBuilder();
            sb.AppendLine($"Steam: {st.SteamDir}\n游戏: {st.Game}\n配置: {st.ConfigFile}\n启动项: 「{st.LaunchOptions}」\n状态: {st.Message}\nSteam 在跑: {SteamLaunch.SteamRunning()}");
            if (st.ConfigFile != null && st.Game != null)
            {
                var orig = File.ReadAllText(st.ConfigFile);
                var off = SteamLaunch.EditLaunchOptions(orig, st.Game.AppId, false)!;
                var on = SteamLaunch.EditLaunchOptions(off, st.Game.AppId, true)!;
                sb.AppendLine($"去掉后: 「{SteamLaunch.ReadLaunchOptions(off, st.Game.AppId)}」  长度差 {off.Length - orig.Length}");
                sb.AppendLine($"加回后: 「{SteamLaunch.ReadLaunchOptions(on, st.Game.AppId)}」  与原文件逐字相同: {on == orig}");
                var noLine = System.Text.RegularExpressions.Regex.Replace(off, "[ \\t]*\"LaunchOptions\"[ \\t]+\"\"\\r?\\n", "", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(2));
                var inserted = SteamLaunch.EditLaunchOptions(noLine, st.Game.AppId, true)!;
                sb.AppendLine($"删掉整行后插入: 「{SteamLaunch.ReadLaunchOptions(inserted, st.Game.AppId)}」  与原文件差 {inserted.Length - orig.Length} 字符");
                int a = inserted.IndexOf("\"LaunchOptions\"\t\t\"-HTTPAPI\"", StringComparison.Ordinal);
                if (a >= 0) sb.AppendLine("插入处上下文:\n" + inserted[Math.Max(0, inserted.LastIndexOf('\n', a - 200))..Math.Min(inserted.Length, a + 120)]);
            }
            File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(true));
            return 0;
        }
        if (args.Contains("--simtest"))
        {
            var outFile = args.SkipWhile(a => a != "--simtest").Skip(1).FirstOrDefault() ?? Path.Combine(AppContext.BaseDirectory, "定位模拟测试.md");
            var store = Data.DataStore.Load(settings.ResolveDataDir());
            File.WriteAllText(outFile, SimTest.Run(store), new UTF8Encoding(true));
            return 0;
        }

        if (args.Contains("--recaltest"))
        {
            var outFile = args.SkipWhile(a => a != "--recaltest").Skip(1).FirstOrDefault(a => !a.StartsWith("--")) ?? Path.Combine(AppContext.BaseDirectory, "重新校准自测.md");
            File.WriteAllText(outFile, RecalTest.Run(settings, args.Contains("--live")), new UTF8Encoding(true));
            return 0;
        }

        // 调试用：--gdishot 输出.png [宽 高] [dark]——不开窗口，把 GDI+ 画法离屏画成图（自动挑一条线路的一趟车）
        if (args.Contains("--gdishot"))
        {
            var rest = args.SkipWhile(a => a != "--gdishot").Skip(1).ToArray();
            var outFile = rest.FirstOrDefault(a => a.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) ?? Path.Combine(AppContext.BaseDirectory, "GDI画法.png");
            var nums = rest.Select(a => int.TryParse(a, out var n) ? n : 0).Where(n => n > 0).ToArray();
            var shot = new Settings
            {
                DataDir = settings.ResolveDataDir(), TswPort = settings.TswPort, TswHost = "127.0.0.1", ApiKey = settings.ApiKey, KeyFile = settings.KeyFile,
                PollMs = settings.PollMs, AutoMatch = false, Lang = settings.Lang, Style = settings.Style, Dark = rest.Contains("dark"), UseWebView = false,
            };
            ApplicationConfiguration.Initialize();
            using var se = new Engine(shot);
            var route = se.Store.Routes.First(r => r.Timetables.Count > 0);
            var svc = route.Timetables[0].Services.Where(x => x.Route.Count > 0).OrderByDescending(x => x.Stops.Count).First();
            se.LoadService(Data.Book.MakeId(route.Code, svc.Tt, svc.Idx));
            using var view = new EbulaView(se, shot) { Size = new System.Drawing.Size(nums.Length > 1 ? nums[0] : 1138, nums.Length > 1 ? nums[1] : 953) };
            using var bmp = new System.Drawing.Bitmap(view.Width, view.Height);
            view.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
            bmp.Save(outFile, System.Drawing.Imaging.ImageFormat.Png);
            return 0;
        }

        // 只开一个（测试时设 TSW_INSTANCE 可以和正在用的那份并排开）
        var instance = Environment.GetEnvironmentVariable("TSW_INSTANCE");
        using var mutex = new Mutex(true, "TswEbula.SingleInstance.lg1016" + (string.IsNullOrWhiteSpace(instance) ? "" : "." + instance), out bool first);
        if (!first)
        {
            MessageBox.Show("TSW 路书已经开着了。", "TSW 路书", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }
        ApplicationConfiguration.Initialize();
        using var engine = new Engine(settings);
        // 调试用：--sim ROUTE/tt/idx [倍速]
        int si = Array.IndexOf(args, "--sim");
        if (si >= 0 && si + 1 < args.Length)
        {
            lock (engine.Sync) { }
            engine.LoadService(args[si + 1]);
            engine.StartSim(si + 2 < args.Length && double.TryParse(args[si + 2], out var x) ? x : 5);
        }
        Application.Run(new MainForm(engine, settings));
        return 0;
    }
}
