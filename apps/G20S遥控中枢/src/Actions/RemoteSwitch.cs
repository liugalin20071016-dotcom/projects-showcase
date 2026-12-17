using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using G20SHub.Input;
using G20SHub.Native;
using G20SHub.UI;

namespace G20SHub.Actions;

/// <summary>
/// 遥控器总开关（长按 🔇 / 托盘）。关闭的效果接近在 USB 拓展坞上关掉接收器：
/// - 系统里禁用遥控器的麦克风（和「声音」面板里右键「禁用」一样，不需要管理员），Windows 自动改用笔记本的阵列麦克风；
/// - 遥控器的媒体键照样拦下，但什么都不做（不调音量、不切歌），☰ ⏻ 也不响应；只有长按 🔇 能重新打开。
///   方向键 / OK / DEL 走键盘接口，分不出是不是遥控器按的（P5 教训，不能拦），关闭期间照常当键盘键用。
/// 不用 ⏻ 当开关：⏻ 发的是 System Control「关机」，Windows 会自己按「按电源按钮时」处理（默认睡眠），程序拦不住。
/// 打开时重新启用麦克风；关闭前它是哪些默认设备（实测是「默认通信设备」），Windows 没自己设回去的话由这里设回去。
/// 状态存在数据目录 remote.json：重启、开机后保持；接收器重新连上时再套用一次（换 USB 口会冒出新的端点）。
/// 从托盘「退出」、卸载时恢复为开启，不留下被禁用的麦克风；新版本接管、紧急重启不动它，由新实例接着套用。
/// </summary>
sealed class RemoteSwitch
{
    static readonly string[] RoleNames = { "默认设备", "多媒体", "默认通信设备" };

    /// <summary>后台线程的结果：提示条文字；麦克风现在是否禁用（null = 没找到遥控器麦克风，状态没变）；关闭前占着的默认角色。</summary>
    sealed record Outcome(string Osd, bool? MicDisabled, Dictionary<int, string> Saved = null);

    readonly string stateFile;
    bool micDisabled;                             // 遥控器麦克风是被这里禁用的（只恢复自己禁用的）
    Dictionary<int, string> savedDefaults = new(); // 角色（0 默认设备 / 1 多媒体 / 2 默认通信设备）→ 遥控器麦克风端点
    bool applying, again, announce;

    public bool Off { get; private set; }

    /// <summary>开关变化（参数：是否已关闭），在界面线程上触发。</summary>
    public event Action<bool> Changed;

    public RemoteSwitch(string dataDir)
    {
        stateFile = Path.Combine(dataDir, "remote.json");
        Load();
        if (Off)
            Log.Write("遥控器：已关闭（长按 🔇 打开）");
    }

    public void Toggle(string why) => Set(!Off, why);

    public void Set(bool off, string why)
    {
        if (off == Off)
            return;
        Off = off;
        Save();
        Log.Write($"[遥控器] {(off ? "关闭" : "开启")}（{why}）");
        Changed?.Invoke(off);
        Apply(true);
    }

    /// <summary>接收器连上时：让麦克风和开关一致（关闭中 → 确认已禁用；已开启但上次没恢复成 → 现在恢复）。</summary>
    public void Reapply(string why)
    {
        if (!Off && !micDisabled)
            return;
        Log.Write($"[遥控器] {why}，套用开关状态（{(Off ? "关闭" : "开启")}）");
        Apply(false);
    }

    /// <summary>托盘「退出」/ 卸载：恢复为开启、启用麦克风，最多等 3 秒（同步，调用后进程就退出）。</summary>
    public void RestoreForExit(string why)
    {
        if (!Off && !micDisabled)
            return;
        Off = false;
        Log.Write($"[遥控器] {why}：恢复为开启");
        var saved = savedDefaults;
        var task = Task.Run(() => EnableMic(saved, 0));
        try
        {
            if (task.Wait(3000) && task.Result.MicDisabled == false)
            {
                micDisabled = false;
                savedDefaults = new();
            }
        }
        catch (Exception e)
        {
            Log.Write("!! 恢复遥控器麦克风失败：" + (e.InnerException ?? e).Message);
        }
        Save();
    }

    /// <summary>
    /// 在后台线程上改麦克风，结果回到界面线程。同一时间只跑一个；跑的过程中开关又变了，做完后按最新状态再来一次。
    /// </summary>
    async void Apply(bool show)
    {
        announce |= show;
        if (applying)
        {
            again = true;
            return;
        }
        applying = true;
        try
        {
            do
            {
                again = false;
                bool off = Off, osd = announce;
                announce = false;
                var saved = savedDefaults;
                int waitMs = osd ? 0 : 5000;  // 接收器刚连上时，音频端点可能比按键接口晚出现
                Outcome o;
                try
                {
                    o = await Task.Run(() => off ? DisableMic(waitMs) : EnableMic(saved, waitMs));
                }
                catch (Exception e)
                {
                    Log.Write("!! 切换遥控器麦克风失败：" + e.Message);
                    o = new Outcome("⚠ 遥控器麦克风切换失败：" + e.Message, null);
                }
                if (o.MicDisabled is bool d)
                {
                    micDisabled = d;
                    if (!d)
                        savedDefaults = new();
                    else if (o.Saved?.Count > 0)
                        savedDefaults = o.Saved;
                    Save();
                }
                if (osd && !again)
                    Osd.Show(o.Osd, ms: 2500);
            } while (again);
        }
        finally
        {
            applying = false;
        }
    }

    // ---------------- 以下在后台线程上运行 ----------------

    static Outcome DisableMic(int waitMs)
    {
        var mics = RemoteMics(waitMs);
        if (mics.Count == 0)
            return new Outcome("📴 遥控器已关闭（接收器没插，插上后自动禁用它的麦克风）", null);

        var active = mics.Where(m => m.State == CoreAudio.StateActive).ToList();
        var saved = new Dictionary<int, string>();
        for (int role = 0; role < RoleNames.Length; role++)
        {
            var id = CoreAudio.Default(CoreAudio.Capture, role);
            if (active.Any(m => m.Id == id))
                saved[role] = id;
        }
        foreach (var m in active)
        {
            if (KeySender.DryRun)
            {
                Log.Write($"[遥控器] dry-run：不禁用麦克风「{m.Name}」");
                continue;
            }
            CoreAudio.SetEnabled(m.Id, false);
            Log.Write($"[遥控器] 已禁用麦克风「{m.Name}」" +
                      (saved.Count > 0 ? $"（原来是{string.Join("、", saved.Keys.Select(r => RoleNames[r]))}）" : ""));
        }
        if (active.Count > 0)
            Thread.Sleep(200);  // 等 Windows 换好默认设备，下面读到的才是新的
        var now = CoreAudio.Default(CoreAudio.Capture, 0);
        var name = now == null ? null : CoreAudio.List(CoreAudio.Capture, CoreAudio.StateActive).FirstOrDefault(m => m.Id == now)?.Name;
        Log.Write($"[遥控器] 现在的默认麦克风：{name ?? "无"}");
        return new Outcome(name == null ? "📴 遥控器已关闭（没有其他可用的麦克风）· 长按 🔇 打开"
                : $"📴 遥控器已关闭 · 麦克风改用「{ShortName(name)}」· 长按 🔇 打开",
            !KeySender.DryRun, saved);
    }

    static Outcome EnableMic(Dictionary<int, string> saved, int waitMs)
    {
        var mics = RemoteMics(waitMs);
        if (mics.Count == 0)
            return new Outcome("🎛 遥控器已开启（接收器没插，插上后自动恢复它的麦克风）", null);

        var disabled = mics.Where(m => m.State == CoreAudio.StateDisabled).ToList();
        foreach (var m in disabled)
        {
            if (KeySender.DryRun)
            {
                Log.Write($"[遥控器] dry-run：不启用麦克风「{m.Name}」");
                continue;
            }
            CoreAudio.SetEnabled(m.Id, true);
            Log.Write($"[遥控器] 已启用麦克风「{m.Name}」");
        }
        // Windows 一般会自己把默认设备设回来（实测如此）；没设回来的按关闭前记下的设
        if (disabled.Count > 0 && saved.Count > 0 && !KeySender.DryRun)
        {
            Thread.Sleep(300);
            foreach (var kv in saved)
                if (mics.Any(m => m.Id == kv.Value) && CoreAudio.Default(CoreAudio.Capture, kv.Key) != kv.Value)
                {
                    CoreAudio.SetDefault(kv.Value, kv.Key);
                    Log.Write($"[遥控器] 把遥控器麦克风设回{RoleNames[kv.Key]}");
                }
        }
        return new Outcome("🎛 遥控器已开启 · 麦克风已恢复", KeySender.DryRun ? null : false);
    }

    /// <summary>遥控器接收器上的录音端点（按所属硬件的 VID 认），没有时最多等 waitMs。</summary>
    static List<CoreAudio.Endpoint> RemoteMics(int waitMs)
    {
        var vid = $"VID_{RemoteKeys.RemoteVendorId:X4}&";
        var t0 = Clock.Ms;
        while (true)
        {
            var mics = CoreAudio.List(CoreAudio.Capture, CoreAudio.StateActive | CoreAudio.StateDisabled)
                .Where(m => m.Hardware.IndexOf(vid, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (mics.Count > 0 || Clock.Ms - t0 >= waitMs)
                return mics;
            Thread.Sleep(500);
        }
    }

    /// <summary>「麦克风阵列 (适用于数字麦克风的英特尔® 智音技术)」→「麦克风阵列」；括号前只剩「麦克风」时保留全名。</summary>
    static string ShortName(string name)
    {
        int i = name.IndexOf(" (", StringComparison.Ordinal);
        var s = i > 0 ? name.Substring(0, i) : name;
        return s == "麦克风" ? name : s;
    }

    // ---------------- 状态文件 ----------------

    void Load()
    {
        if (!File.Exists(stateFile))
            return;
        try
        {
            if (new JavaScriptSerializer().DeserializeObject(File.ReadAllText(stateFile, Encoding.UTF8)) is not Dictionary<string, object> d)
                return;
            Off = d.TryGetValue("off", out var off) && off is true;
            micDisabled = d.TryGetValue("mic_disabled", out var md) && md is true;
            if (d.TryGetValue("defaults", out var defs) && defs is Dictionary<string, object> roles)
                foreach (var kv in roles)
                    if (int.TryParse(kv.Key, out int role) && role is >= 0 and < 3 && kv.Value is string id)
                        savedDefaults[role] = id;
        }
        catch (Exception e)
        {
            Log.Write($"!! 读取 remote.json 失败：{e.Message}");
        }
    }

    void Save()
    {
        try
        {
            var d = new Dictionary<string, object>
            {
                ["off"] = Off,
                ["mic_disabled"] = micDisabled,
                ["defaults"] = savedDefaults.ToDictionary(kv => kv.Key.ToString(), kv => (object)kv.Value),
            };
            File.WriteAllText(stateFile, new JavaScriptSerializer().Serialize(d), new UTF8Encoding(false));
        }
        catch (Exception e)
        {
            Log.Write($"!! 保存 remote.json 失败：{e.Message}");
        }
    }
}
