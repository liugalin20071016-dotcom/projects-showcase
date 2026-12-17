using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace GeekFan.App;

/// <summary>
/// Thin native shell: a WebView2 page for the interface, a tray icon, and a pipe client.
/// The page talks to the service through this window; app-level commands start with "app.".
/// </summary>
internal sealed class MainForm : Form
{
    private const string Host = "app.geekfan";
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly ServiceClient _client = new();
    private readonly NotifyIcon _tray = new();
    private readonly ToolStripMenuItem _trayStatus = new("正在连接…") { Enabled = false };
    private readonly ToolStripMenuItem _trayToggle = new("自定义曲线");
    private readonly ToolStripMenuItem _trayMode = new("切换到极客模式");
    private readonly ToolStripMenuItem _trayGpu = new("独显独占（后台程序改用核显）");
    private readonly GpuSwitch _gpu = new();
    private readonly System.Windows.Forms.Timer _gpuTimer = new() { Interval = 2000 };
    private GpuMonitor? _monitor;
    private bool _gpuBusy;
    // The discrete GPU's memory is watched every second whether or not the window is open, so an overflow is
    // reported as it happens; the full GPU page (engines, every process) still refreshes every 2 s while open.
    private readonly System.Windows.Forms.Timer _memTimer = new() { Interval = 1000 };
    private GpuMemoryWatch? _memWatch;
    private bool _memBusy;
    private bool _spillAlerted;
    private DateTime _spillClearSince = DateTime.MaxValue;
    private bool _balloonIsSpill;
    private string? _pendingView;
    private bool _startHidden;
    private bool _exiting;
    private bool _pageReady;
    private bool _clientStarted;
    private TrayTone? _trayTone;
    private Icon? _trayIcon;
    private bool _enabled;
    private string? _mode;
    private bool _connected;
    private string? _connectionError;

    public MainForm(bool startHidden)
    {
        _startHidden = startHidden;
        Text = "GeekFan";
        Icon = Glyphs.AppIcon(32);
        // Sized and centred in OnLoad, once the monitor it opens on (and so its DPI) is known.
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.PageBackground;
        _web.DefaultBackgroundColor = Theme.PageBackground;
        Controls.Add(_web);

        BuildTray();
        _client.MessageReceived += line => BeginInvokeSafe(() => OnServiceMessage(line));
        _client.ConnectionChanged += (connected, error) => BeginInvokeSafe(() => OnConnectionChanged(connected, error));
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        // Memory use and the restart list only matter while the window is open.
        _gpuTimer.Tick += (_, _) => PostGpu();
        VisibleChanged += (_, _) => _gpuTimer.Enabled = Visible;
        _memTimer.Tick += (_, _) => WatchGpuMemory();
        _memTimer.Start();
        // The page is created on first show; a tray-only start costs no browser process.
        Shown += async (_, _) => await InitializeWebAsync();
    }

    public void ShowMainWindow()
    {
        _startHidden = false;
        ShowInTaskbar = true;
        Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
    }

    // ---------- window size ----------
    // The page is laid out for a 1280×800 logical content area (WindowPlacement). The first time the window
    // opens it gets that size at the DPI of the monitor it opens on (the one under the pointer, which is
    // where the tray icon was clicked), centred in that monitor's work area. Later opens keep whatever
    // size and place the user left it at.

    private bool _placed;
    private bool _placing;

    protected override void OnLoad(EventArgs e)
    {
        var screen = Screen.FromPoint(Cursor.Position);
        PlaceWindow(WindowPlacement.DpiOf(screen), screen);
        base.OnLoad(e);
    }

    protected override void OnShown(EventArgs e)
    {
        // Moving the still-hidden window onto another monitor can change its DPI under it; now that it is on
        // screen, DeviceDpi is the real one. Re-apply once if the client area does not match it.
        if (!_placed)
        {
            _placed = true;
            var expected = new Size(WindowPlacement.Scale(WindowPlacement.Content.Width, DeviceDpi), WindowPlacement.Scale(WindowPlacement.Content.Height, DeviceDpi));
            if (Math.Abs(ClientSize.Width - expected.Width) > 2 || Math.Abs(ClientSize.Height - expected.Height) > 2)
                PlaceWindow(DeviceDpi, Screen.FromHandle(Handle));
        }
        base.OnShown(e);
    }

    private void PlaceWindow(int dpi, Screen screen)
    {
        var cp = CreateParams;
        var (bounds, minimum) = WindowPlacement.Compute(dpi, screen.WorkingArea, cp.Style, cp.ExStyle);
        _placing = true;
        try
        {
            MinimumSize = Size.Empty;
            Bounds = bounds;
            MinimumSize = minimum;
        }
        finally
        {
            _placing = false;
        }
    }

    /// <summary>
    /// Dragged to a monitor with another scale: take the rectangle Windows suggests, which keeps the same
    /// logical size, so the page looks the same on both screens.
    /// </summary>
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (_placing)
            return;
        var cp = CreateParams;
        var bounds = e.SuggestedRectangle;
        var minimum = WindowPlacement.MinimumFor(e.DeviceDpiNew, cp.Style, cp.ExStyle);
        MinimumSize = Size.Empty;
        Bounds = bounds;
        MinimumSize = new Size(Math.Min(minimum.Width, bounds.Width), Math.Min(minimum.Height, bounds.Height));
    }

    protected override void SetVisibleCore(bool value)
    {
        if (_startHidden && value)
        {
            if (!IsHandleCreated)
                CreateHandle();
            value = false;
        }
        base.SetVisibleCore(value);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyToWindow(Handle);
        if (_clientStarted)
            return;
        _clientStarted = true;
        _client.Start();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _gpuTimer.Dispose();
            _memTimer.Dispose();
            _monitor?.Dispose();
            _memWatch?.Dispose();
            _client.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _trayIcon?.Dispose();
            _web.Dispose();
        }
        base.Dispose(disposing);
    }

    private async Task InitializeWebAsync()
    {
        try
        {
            var dataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GeekFan", "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(null, dataFolder);
            await _web.EnsureCoreWebView2Async(environment);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法启动界面组件（WebView2）：" + ex.Message, "GeekFan", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var core = _web.CoreWebView2;
        var settings = core.Settings;
#if DEBUG
        settings.AreDevToolsEnabled = true;
#else
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
#endif
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.DenyCors);
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.NavigationStarting += (_, args) =>
        {
            if (!args.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase))
                args.Cancel = true;
        };
        core.WebMessageReceived += (_, args) => OnPageMessage(args.WebMessageAsJson);
        core.Navigate($"https://{Host}/index.html");
    }

    private void OnPageMessage(string json)
    {
        JsonNode? message;
        try
        {
            message = JsonNode.Parse(json);
        }
        catch
        {
            return;
        }
        var type = message?["type"]?.GetValue<string>();
        if (type is null)
            return;
        if (!type.StartsWith("app.", StringComparison.Ordinal))
        {
            _ = _client.SendAsync(message!.ToJsonString());
            return;
        }

        switch (type)
        {
            case "app.ready":
                _pageReady = true;
                PostConnection();
                PostAppSettings();
                PostGpu();
                if (_pendingView is { } view)
                    Post(new JsonObject { ["type"] = "app.showView", ["view"] = view });
                _pendingView = null;
                if (_connected)
                    _ = _client.SendAsync("{\"id\":0,\"type\":\"subscribe\"}");
                break;
            case "app.setAutostart":
                try
                {
                    Autostart.Enabled = message!["enabled"]?.GetValue<bool>() ?? false;
                }
                catch (Exception ex)
                {
                    Post(new JsonObject { ["type"] = "app.error", ["error"] = ex.Message });
                }
                PostAppSettings();
                break;
            case "app.setGpuExclusive":
                SetGpuExclusive(message!["enabled"]?.GetValue<bool>() ?? false);
                break;
            case "app.endProcess":
                EndProcess(message!["name"]?.GetValue<string>() ?? string.Empty);
                break;
            case "app.gpuMove":
            {
                var name = message!["name"]?.GetValue<string>() ?? string.Empty;
                var toIntegrated = message["toIntegrated"]?.GetValue<bool>() ?? true;
                RunGpuAction(() => _gpu.Move(name, toIntegrated), toIntegrated ? "切到核显" : "切到独显");
                break;
            }
            case "app.openLogs":
                var logs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GeekFan", "logs");
                if (Directory.Exists(logs))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{logs}\"") { UseShellExecute = true });
                break;
            case "app.hide":
                Hide();
                break;
            case "app.theme":
                // The page switched between its normal and geek (red) theme: match the title bar and backdrop.
                Theme.Geek = message!["geek"]?.GetValue<bool>() ?? false;
                BackColor = Theme.PageBackground;
                _web.DefaultBackgroundColor = Theme.PageBackground;
                if (IsHandleCreated)
                    Theme.ApplyToWindow(Handle);
                break;
            case "app.quit":
                ExitApplication();
                break;
        }
    }

    private void OnServiceMessage(string line)
    {
        if (_pageReady)
            _web.CoreWebView2?.PostWebMessageAsJson(line);
        if (!line.Contains("\"type\":\"status\"", StringComparison.Ordinal))
            return;
        try
        {
            using var document = JsonDocument.Parse(line);
            UpdateTray(document.RootElement.GetProperty("data"));
        }
        catch
        {
        }
    }

    private void OnConnectionChanged(bool connected, string? error)
    {
        _connected = connected;
        _connectionError = error;
        PostConnection();
        if (!connected)
        {
            SetTray(TrayTone.Offline, "GeekFan · 未连接后台服务", "未连接后台服务");
            _trayToggle.Enabled = false;
            _trayMode.Enabled = false;
        }
    }

    private void PostConnection() =>
        Post(new JsonObject { ["type"] = "connection", ["connected"] = _connected, ["error"] = _connectionError });

    private void PostAppSettings() =>
        Post(new JsonObject
        {
            ["type"] = "app.settings",
            ["data"] = new JsonObject
            {
                ["autostart"] = Autostart.Enabled,
                ["version"] = Application.ProductVersion.Split('+')[0]
            }
        });

    private async void PostGpu()
    {
        if (!_pageReady || _gpuBusy)
            return;
        _gpuBusy = true;
        try
        {
            var data = await Task.Run(ReadGpu);
            Post(new JsonObject { ["type"] = "app.gpu", ["data"] = data });
        }
        catch
        {
        }
        finally
        {
            _gpuBusy = false;
        }
    }

    private async void WatchGpuMemory()
    {
        if (_memBusy)
            return;
        _memBusy = true;
        try
        {
            var sample = await Task.Run(() => (_memWatch ??= new GpuMemoryWatch()).Read());
            if (sample is not { } m)
                return;
            if (Visible)
                Post(new JsonObject
                {
                    ["type"] = "app.gpuMem",
                    ["data"] = new JsonObject
                    {
                        ["dedicatedUsedMB"] = m.DedicatedUsedMB,
                        ["dedicatedTotalMB"] = m.DedicatedTotalMB,
                        ["sharedUsedMB"] = m.SharedUsedMB,
                        ["spilling"] = m.Spilling
                    }
                });

            // One alert per overflow: it re-arms only after a full minute without one, so memory hovering at
            // the edge does not alert every few seconds.
            if (m.Spilling)
            {
                _spillClearSince = DateTime.MaxValue;
                if (!_spillAlerted)
                {
                    _spillAlerted = true;
                    await AlertSpill(m);
                }
            }
            else if (_spillAlerted)
            {
                if (_spillClearSince == DateTime.MaxValue)
                    _spillClearSince = DateTime.UtcNow;
                else if (DateTime.UtcNow - _spillClearSince >= TimeSpan.FromMinutes(1))
                    _spillAlerted = false;
            }
        }
        catch
        {
        }
        finally
        {
            _memBusy = false;
        }
    }

    private async Task AlertSpill(GpuMemoryWatch.Sample m)
    {
        // Name the program holding the most video memory, unless a GPU switch has the monitor busy right now:
        // the alert must not wait for that.
        var top = await Task.Run(() =>
        {
            if (!Monitor.TryEnter(_gpu, 300))
                return null;
            try
            {
                _monitor ??= new GpuMonitor();
                var discrete = _monitor.Read().FirstOrDefault(a => a?["kind"]?.GetValue<string>() == "discrete");
                return discrete?["processes"]?.AsArray().FirstOrDefault() is { } p
                    ? $"{p["name"]?.GetValue<string>()} {p["dedicatedMB"]!.GetValue<double>() / 1024:0.0} GB"
                    : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                Monitor.Exit(_gpu);
            }
        });
        var detail = $"独显 {m.DedicatedUsedMB / 1024:0.0} / {m.DedicatedTotalMB / 1024:0.0} GB 已满，"
            + $"{m.SharedUsedMB / 1024:0.0} GB 放进了内存，画面可能会卡。"
            + (top is null ? string.Empty : $"占得最多：{top}。")
            + "点这里查看。";
        _balloonIsSpill = true;
        _tray.ShowBalloonTip(8000, "显存溢出到内存", detail, ToolTipIcon.Warning);
    }

    /// <summary>Measures every GPU, then which one each switchable app is really on. Call off the UI thread.</summary>
    private JsonObject ReadGpu()
    {
        lock (_gpu)
        {
            _monitor ??= new GpuMonitor();
            var adapters = _monitor.Read();
            var snapshot = _gpu.Snapshot(adapters);
            snapshot["adapters"] = adapters;
            return snapshot;
        }
    }

    private void SetGpuExclusive(bool enabled) =>
        RunGpuAction(() => _gpu.SetEnabled(enabled), enabled ? "独显独占已开启" : "独显独占已关闭", fromTray: true, enabling: enabled);

    /// <summary>
    /// Runs one switch action off the UI thread and reports what happened: which programs switched without
    /// closing, which switch only after being reopened, which were switched too recently. Nothing is closed here.
    /// </summary>
    private async void RunGpuAction(Func<GpuSwitch.SwitchResult> action, string title, bool fromTray = false, bool enabling = false)
    {
        _trayGpu.Enabled = false;
        try
        {
            var result = await Task.Run(action);
            var parts = new List<string>();
            if (result.Moved.Count > 0)
                parts.Add($"{string.Join("、", result.Moved)} 已切换，程序没有关闭");
            if (result.NeedReopen.Count > 0)
                parts.Add($"{string.Join("、", result.NeedReopen)} 要重新打开才会切换");
            if (result.TooSoon.Count > 0)
                parts.Add($"{string.Join("、", result.TooSoon)} 刚切换过两次，为免程序退回软件渲染，过两分钟再试");
            var detail = parts.Count > 0
                ? string.Join("；", parts) + "。"
                : enabling
                    ? "现在可以在显卡页把程序在独显和核显两列之间拖动。关闭独显独占或重启电脑后全部恢复。"
                    : "所有程序已恢复原来的显卡设置。";
            if (fromTray)
                ShowBalloon(title, detail, ToolTipIcon.None);
            Post(new JsonObject { ["type"] = "app.gpuChanged", ["title"] = title, ["detail"] = detail });
            // A restarted GPU subprocess needs a few seconds before its memory shows on the new GPU.
            PostGpu();
            await Task.Delay(3000);
        }
        catch (Exception ex)
        {
            if (fromTray)
                ShowBalloon(title + "失败", ex.Message, ToolTipIcon.Warning);
            Post(new JsonObject { ["type"] = "app.error", ["error"] = ex.Message });
        }
        finally
        {
            _trayGpu.Enabled = true;
            _trayGpu.Checked = _gpu.Enabled;
            PostGpu();
        }
    }

    /// <summary>Ends every process of one program after the page has asked the user to confirm.</summary>
    private async void EndProcess(string name)
    {
        var result = await Task.Run(() => ProcessKiller.EndAll(name));
        var text = result.Error
            ?? (result.Failed == 0
                ? $"已结束 {name}（{result.Ended} 个进程）"
                : $"已结束 {name} 的 {result.Ended} 个进程，{result.Failed} 个没有权限结束");
        Post(new JsonObject { ["type"] = "app.processEnded", ["name"] = name, ["text"] = text, ["ok"] = result.Error is null && result.Failed == 0 });
        // Give the processes a moment to disappear from the counters.
        await Task.Delay(800);
        PostGpu();
    }

    private void ShowBalloon(string title, string detail, ToolTipIcon icon)
    {
        _balloonIsSpill = false;
        _tray.ShowBalloonTip(5000, title, detail, icon);
    }

    private void Post(JsonNode message)
    {
        if (_pageReady)
            _web.CoreWebView2?.PostWebMessageAsJson(message.ToJsonString());
    }

    private void BuildTray()
    {
        var menu = new ContextMenuStrip();
        var open = new ToolStripMenuItem("打开 GeekFan", null, (_, _) => ShowMainWindow());
        open.Font = new Font(open.Font, FontStyle.Bold);
        _trayToggle.Click += async (_, _) =>
            await _client.SendAsync(JsonSerializer.Serialize(new { id = -1, type = "setEnabled", payload = new { enabled = !_enabled } }));
        _trayMode.Click += async (_, _) =>
            await _client.SendAsync(JsonSerializer.Serialize(new { id = -1, type = "switchMode", payload = new { mode = _mode == "geek" ? "performance" : "geek" } }));
        _trayGpu.Checked = _gpu.Enabled;
        _trayGpu.Click += (_, _) => SetGpuExclusive(!_gpu.Enabled);
        menu.Items.AddRange([
            _trayStatus,
            new ToolStripSeparator(),
            open,
            _trayToggle,
            _trayMode,
            new ToolStripSeparator(),
            _trayGpu,
            new ToolStripSeparator(),
            new ToolStripMenuItem("退出界面（后台服务继续运行）", null, (_, _) => ExitApplication())
        ]);
        _tray.ContextMenuStrip = menu;
        _tray.BalloonTipClicked += (_, _) =>
        {
            if (!_balloonIsSpill)
                return;
            ShowMainWindow();
            if (_pageReady)
                Post(new JsonObject { ["type"] = "app.showView", ["view"] = "gpu" });
            else
                _pendingView = "gpu";
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
                return;
            if (Visible)
                Hide();
            else
                ShowMainWindow();
        };
        SetTray(TrayTone.Offline, "GeekFan · 正在连接", "正在连接后台服务…");
        _tray.Visible = true;
    }

    private void UpdateTray(JsonElement status)
    {
        var state = status.GetProperty("state").GetString();
        var blocker = status.GetProperty("blocker").GetString();
        var dryRun = status.GetProperty("dryRun").GetBoolean();
        _enabled = status.GetProperty("enabled").GetBoolean();
        _mode = status.GetProperty("mode").GetString();
        double? cpu = status.TryGetProperty("cpuTempC", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : null;
        int? fan = status.TryGetProperty("fan1Rpm", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetInt32() : null;

        var (tone, label) = state == "custom"
            ? (dryRun ? TrayTone.Attention : TrayTone.Active, dryRun ? "演练模式" : "自定义曲线运行中")
            : blocker switch
            {
                "disabled" or "notGeekMode" or "suspended" => (TrayTone.Idle, "联想固件控制"),
                _ => (TrayTone.Attention, "已暂停接管")
            };
        var detail = $"{label}{(cpu is { } t ? $" · CPU {t:0}°C" : string.Empty)}{(fan is { } r ? $" · {r} RPM" : string.Empty)}";
        SetTray(tone, "GeekFan · " + detail, detail);
        _trayToggle.Enabled = true;
        _trayToggle.Checked = _enabled;
        _trayMode.Enabled = _mode is "geek" or "performance";
        _trayMode.Text = _mode == "geek" ? "切换到性能模式" : "切换到极客模式";
    }

    private void SetTray(TrayTone tone, string tooltip, string menuText)
    {
        _tray.Text = tooltip.Length > 127 ? tooltip[..127] : tooltip;
        _trayStatus.Text = menuText;
        if (_trayTone == tone)
            return;
        _trayTone = tone;
        var previous = _trayIcon;
        _trayIcon = Glyphs.TrayIcon(tone, Theme.TaskbarUsesDark);
        _tray.Icon = _trayIcon;
        previous?.Dispose();
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General)
            return;
        BeginInvokeSafe(() =>
        {
            BackColor = Theme.PageBackground;
            _web.DefaultBackgroundColor = Theme.PageBackground;
            if (IsHandleCreated)
                Theme.ApplyToWindow(Handle);
            var tone = _trayTone;
            _trayTone = null;
            if (tone is { } t)
                SetTray(t, _tray.Text, _trayStatus.Text ?? string.Empty);
        });
    }

    private void ExitApplication()
    {
        _exiting = true;
        _tray.Visible = false;
        Close();
        Application.Exit();
    }

    private void BeginInvokeSafe(Action action)
    {
        if (IsDisposed || !IsHandleCreated)
            return;
        try
        {
            BeginInvoke(action);
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
