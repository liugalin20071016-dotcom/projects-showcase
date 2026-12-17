// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using System.Text;
using TswEbula.Data;

namespace TswEbula;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var settings = Settings.Load();
        if (args.Length > 0 && args[0] == "--report")
        {
            var store = DataStore.Load(settings.ResolveDataDir());
            var md = Report.Make(store);
            var outFile = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "数据体检报告.md");
            File.WriteAllText(outFile, md, new UTF8Encoding(true));
            return 0;
        }
        return App.Run(settings, args);
    }
}
