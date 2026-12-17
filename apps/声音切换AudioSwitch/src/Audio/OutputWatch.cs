using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Threading;

namespace AudioSwitch.Audio;

/// <summary>
/// 「明明切到了蓝牙耳机，声音却还在扬声器 / 有线耳机里」的两种原因，这里各盯一种：
/// 1. 程序不跟随切换：有些程序开始播放时把声音流开在当时的设备上，之后默认设备再怎么换它也不动。
///    切换后 1.5 秒看一眼：还有谁在旧设备上真的出声，就提示是哪个程序。
/// 2. 耳机自己断了：蓝牙耳机被手机抢走、放回盒子、信号断开时，Windows 会悄悄把默认输出退回扬声器。
///    这种情况提示「XX 已断开，声音改由 YY 播放」。
/// 两种都写进日志，下次再遇到能查清是哪一种。
/// </summary>
sealed class OutputWatch
{
    readonly AudioDevices _devs;
    readonly Dispatcher _ui;
    readonly Action<string, string, string> _flash;   // glyph, title, sub
    readonly uint _selfPid = (uint)Process.GetCurrentProcess().Id;

    string? _lastDefault;            // 上一次看到的默认输出（用来判断「是谁断开了」）
    string? _ownTarget;              // 本工具刚切过去的设备
    DateTime _ownAt;
    DispatcherTimer? _check;

    public const string WarnGlyph = "";

    public OutputWatch(AudioDevices devs, Dispatcher ui, Action<string, string, string> flash)
    {
        _devs = devs; _ui = ui; _flash = flash;
        _lastDefault = devs.DefaultId(EDataFlow.Render, ERole.Multimedia);
        devs.DefaultChanged += (flow, role, id) =>
        {
            if (flow == EDataFlow.Render && role == ERole.Multimedia)
                _ui.BeginInvoke(new Action(() => OnDefaultChanged(id)));
        };
        devs.StateChanged += (id, state) => _ui.BeginInvoke(new Action(() => OnStateChanged(id, state)));
    }

    /// <summary>本工具切换了输出设备之后调用。</summary>
    public void AfterOwnSwitch(AudioDevice to)
    {
        _ownTarget = to.Id;
        _ownAt = DateTime.Now;
        _lastDefault = to.Id;

        // 跟随切换的程序一般 1 秒内就挪过去了；1.5 秒后开始采样，采 4 次（电平是瞬时值，取最大）
        _check?.Stop();
        var peaks = new Dictionary<(string dev, uint pid), (AudioSession s, float peak)>();
        int n = 0;
        _check = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(1500) };
        _check.Tick += (s, e) =>
        {
            _check!.Interval = TimeSpan.FromMilliseconds(150);
            Sample(to.Id, peaks);
            if (++n < 4) return;
            _check.Stop();
            if (_devs.DefaultId(EDataFlow.Render, ERole.Multimedia) != to.Id) return;   // 期间又被换走了
            Report(to, peaks.Values.Where(v => v.peak > 0.02f).Select(v => v.s).ToList());
        };
        _check.Start();
    }

    /// <summary>采一次样：默认设备之外，哪些程序的会话在出声。</summary>
    void Sample(string defaultId, Dictionary<(string, uint), (AudioSession s, float peak)> peaks)
    {
        foreach (var s in Stragglers(_devs, defaultId, _selfPid))
        {
            var key = (s.DeviceId, s.Pid);
            if (!peaks.TryGetValue(key, out var old) || s.Peak > old.peak) peaks[key] = (s, s.Peak);
        }
    }

    /// <summary>不在默认设备上、又是活动状态的程序会话（不含系统声音和本工具自己）。</summary>
    public static IEnumerable<AudioSession> Stragglers(AudioDevices devs, string defaultId, uint selfPid) =>
        devs.Sessions(false).Where(s => s.DeviceId != defaultId && s.State == AudioSessionState.Active
                                        && !s.IsSystemSounds && s.Pid != 0 && s.Pid != selfPid);

    void Report(AudioDevice to, List<AudioSession> stuck)
    {
        if (stuck.Count == 0) return;
        var apps = stuck.Select(s => s.App).Distinct().ToList();
        // 有线耳机和蓝牙耳机都叫「耳机」：和目标设备同名时说全名，免得看不出是哪个
        string where = string.Join("、", stuck.Select(s => ShortName(s.DeviceName) == to.Name ? s.DeviceName : ShortName(s.DeviceName)).Distinct());
        string who = apps.Count == 1 ? apps[0] : $"{apps[0]} 等 {apps.Count} 个程序";
        Log.Write($"切到 {to.FullName} 后，仍在旧设备出声：" + string.Join("；", stuck.Select(s => $"{s.App} @ {s.DeviceName}")));
        _flash(WarnGlyph, $"{who} 还在{where}出声", "它不跟随系统切换，暂停再播放或重开它即可");
    }

    void OnDefaultChanged(string? id)
    {
        var old = _lastDefault;
        _lastDefault = id;
        if (id == null || id == old) return;
        bool ours = id == _ownTarget && (DateTime.Now - _ownAt).TotalSeconds < 3;
        if (ours) return;

        var now = _devs.Get(id);
        var before = old == null ? null : _devs.Get(old);
        if (before != null && before.State != DeviceState.Active)
        {
            // 原来的默认设备没了（蓝牙断开、拔掉）→ Windows 自动退回到别的设备
            Log.Write($"{before.FullName} 断开（状态 {before.State}），Windows 把默认输出改回 {now?.FullName ?? id}");
            _flash(WarnGlyph, before.FullName + " 已断开", "声音改由 " + (now?.FullName ?? "其他设备") + " 播放");
        }
        else
        {
            Log.Write($"默认输出被系统或其他程序改为 {now?.FullName ?? id}（不是声音切换改的）");
        }
    }

    void OnStateChanged(string id, int state)
    {
        var d = _devs.Get(id);
        if (d == null) return;
        Log.Write($"{(d.IsInput ? "输入" : "输出")}设备{(state == DeviceState.Active ? "连上" : "断开")}：{d.FullName}（状态 {state}）");
    }

    /// <summary>「扬声器 (Realtek(R) Audio)」在提示里只说「扬声器」。</summary>
    static string ShortName(string full)
    {
        int i = full.IndexOf(" (", StringComparison.Ordinal);
        return i > 0 ? full.Substring(0, i) : full;
    }
}
