using System.Text.Json;
using Microsoft.Win32;

namespace ClaudePet;

/// <summary>设置存在 %APPDATA%\ClaudePet\settings.json。这里只有窗口位置和几个开关，不含任何按键内容。</summary>
internal sealed class Settings
{
    public int? X { get; set; }
    public int? Y { get; set; }
    public int SleepSeconds { get; set; } = 30;    // 0 = 不睡觉
    public string Hand { get; set; } = "right";    // right / left
    public const double DefaultScale = 0.6;       // 键盘掉头后缩小（试过 25%、50%，Galin 说看不清、再大点，定为 60%）
    public double Scale { get; set; } = DefaultScale; // 0.15 ~ 1.6
    public double Opacity { get; set; } = 1.0;     // 0.3 ~ 1.0
    public bool Visible { get; set; } = true;
    // 帧率上限（自用版）：动起来时最多这么多帧，没动静时网页自己再降到 30 帧、睡着 20 帧。0 = 跟屏幕刷新率（这台是 120Hz，CPU 高很多）
    public int MaxFps { get; set; } = 60;
    // 动画（自用版）：smooth = 流畅（默认，醒着一直按上限画，睡着 30 帧）；balanced = 均衡（醒着没动静 30 帧、睡着 20 帧，12-12 的省电分档）；saver = 省电（最多 30 帧）
    public string Motion { get; set; } = "smooth";
    // 高清（自用版，默认开）：按 2 倍设备像素画再缩小（超采样），边缘和字更锐利；关掉省一些显卡
    public bool Sharp { get; set; } = true;
    // 「等你批准」最长挂多久（分钟）就自动清掉，所有来源（Claude / Codex / Antigravity）都算；从进入等批准那一刻算，期间重复报 waiting 不续时间。
    // 兜底用：Claude 在批准框上按 Esc 打断不会有结束事件。原来 30 分钟，Galin 12-13 定 2 分钟。≤0 或不是数字按 2 算，最长 1440
    public double WaitingTimeoutMinutes { get; set; } = 2;
    // Claude A 圆环读哪份登录信息（.credentials.json）。null = D:\Agent\claude-A\config\.credentials.json（给大号单独登录的配置目录）
    public string? QuotaAPath { get; set; }

    // ---- 减少遮挡（右键菜单里的三个开关；家用版默认不开「靠近就变透明」，妈妈用不惯按住 Ctrl） ----
#if FAMILY
    public bool GhostNear { get; set; } = false;
    public bool FadeOnChange { get; set; } = false;
#else
    public bool GhostNear { get; set; } = true;       // 光标靠近就淡到 FadeOpacity 并整个点穿；按住 Ctrl 才恢复实体
    public bool FadeOnChange { get; set; } = true;    // 身后被挡住的画面在变（视频、滚动、打字）就淡到 FadeOpacity 并点穿；开着时桌宠不进截图 / 录屏 / 共享屏幕
#endif
    public double FadeOpacity { get; set; } = 0.3;    // 两种淡出统一一档（Galin 定 30%）
    public double FadeStillSeconds { get; set; } = 3; // 身后连续静止这么久就慢慢恢复
    public bool EdgeDock { get; set; } = true;        // 拖到屏幕底边 / 左右边缘时贴边，平时缩进去，提醒或 Ctrl+光标碰到时探出来
    public bool HideFullscreen { get; set; } = true;  // 前台是全屏的视频、PPT、游戏时自动隐藏
    public string Dock { get; set; } = "none";        // 现在贴在哪条边：none / bottom / left / right

    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudePet");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }
}

internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "ClaudePet";

    public static bool Enabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(Name) is string;
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue(Name, "\"" + Environment.ProcessPath + "\"");
            else k.DeleteValue(Name, false);
        }
    }
}
