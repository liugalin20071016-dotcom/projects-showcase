using System.Diagnostics;

namespace GeekFan.App;

/// <summary>
/// Ends every process of one program for the signed-in user (like Task Manager's "结束任务" on a group).
/// System processes, the shell and GeekFan itself are refused; other users' and elevated processes
/// cannot be touched by this non-elevated app anyway and are reported as failures.
/// </summary>
internal static class ProcessKiller
{
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "MemCompression", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "LsaIso", "svchost", "dwm", "fontdrvhost", "sihost", "ctfmon", "explorer", "StartMenuExperienceHost",
        "ShellExperienceHost", "SearchHost", "TextInputHost", "RuntimeBroker", "dllhost", "conhost", "audiodg",
        "spoolsv", "taskhostw", "WUDFHost", "SecurityHealthSystray", "SecurityHealthService", "MsMpEng",
        // GeekFan's own window renders through WebView2, which many other apps share too.
        "GeekFan", "GeekFan.Service", "msedgewebview2"
    };

    public static bool IsProtected(string name) => Protected.Contains(name);

    public sealed record Result(int Ended, int Failed, string? Error);

    public static Result EndAll(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['\\', '/', ':']) >= 0)
            return new Result(0, 0, "进程名无效。");
        if (IsProtected(name))
            return new Result(0, 0, $"{name} 是系统或 GeekFan 自身需要的进程，不能从这里结束。");

        var session = Process.GetCurrentProcess().SessionId;
        int ended = 0, failed = 0;
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                if (process.SessionId != session)
                    continue;
                try
                {
                    process.Kill(entireProcessTree: false);
                    ended++;
                }
                catch (InvalidOperationException)
                {
                    // Already exited, e.g. a child that went down with its parent.
                }
                catch
                {
                    failed++;
                }
            }
        }
        return new Result(ended, failed, ended == 0 && failed == 0 ? $"{name} 没有在运行。" : null);
    }
}
