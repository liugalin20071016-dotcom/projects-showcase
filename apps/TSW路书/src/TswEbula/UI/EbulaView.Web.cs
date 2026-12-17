// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace TswEbula.UI;

public sealed partial class EbulaView
{
    const string PageOrigin = "https://tsw-ebula-lg1016.invalid";
    const string PageUrl = PageOrigin + "/index.html";
    static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    static readonly Dictionary<string, (string Name, string ContentType)> WebAssets = new()
    {
        [PageUrl] = ("index.html", "text/html"),
        [PageOrigin + "/panel.css"] = ("panel.css", "text/css"),
        [PageOrigin + "/panel.js"] = ("panel.js", "text/javascript"),
        [PageOrigin + "/webview.js"] = ("webview.js", "text/javascript")
    };

    WebView2? _web;
    bool _pageListening, _webReady, _webFailed;
    long _webStarted;
    string? _lastFrame;

    public void ApplyDisplaySettings()
    {
        ReloadFont();
        if (!_s.UseWebView)
        {
            RemoveWebView();
            _webFailed = false;
        }
        else if (_web == null && !_webFailed)
        {
            _ = StartWebViewAsync();
        }
        RefreshDisplay();
        if (_webReady) _web!.Focus(); else Focus();
    }

    async Task StartWebViewAsync()
    {
        var web = new WebView2 { Dock = DockStyle.Fill, Visible = false, DefaultBackgroundColor = FrameBg };
        _web = web;
        _webStarted = Environment.TickCount64;
        Controls.Add(web);
        try
        {
            // 测试用：设了 TSW_WEBVIEW_DEBUG_PORT 才开本机调试口（自动化测试按住按键用），平时不开
            var debugPort = Environment.GetEnvironmentVariable("TSW_WEBVIEW_DEBUG_PORT");
            var args = "--disable-gpu --disable-background-networking"
                + (int.TryParse(debugPort, out var port) && port is > 1024 and < 65536 ? $" --remote-debugging-port={port}" : "");
            var options = new CoreWebView2EnvironmentOptions(args);
            var profile = Path.Combine(AppContext.BaseDirectory, "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile, options: options);
            if (_web != web) return;
            await web.EnsureCoreWebView2Async(environment);
            if (_web != web) return;

            var core = web.CoreWebView2;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.NavigationStarting += (_, e) => e.Cancel = e.Uri != PageUrl;
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess) BeginInvoke(() => WebFailed(web, e.WebErrorStatus.ToString()));
            };
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                    or CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                    BeginInvoke(() => WebFailed(web, e.ProcessFailedKind.ToString()));
            };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) => ServePageAsset(environment, e);
            core.WebMessageReceived += (_, e) => ReceiveWebInput(web, e);
            core.Navigate(PageUrl);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or FileNotFoundException
            or UnauthorizedAccessException or WebView2RuntimeNotFoundException)
        {
            WebFailed(web, ex.Message);
        }
    }

    static void ServePageAsset(CoreWebView2Environment environment, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (e.Request.Method == "GET" && WebAssets.TryGetValue(e.Request.Uri, out var asset))
        {
            var stream = typeof(EbulaView).Assembly.GetManifestResourceStream("TswEbula.UI.Web." + asset.Name);
            if (stream != null)
            {
                e.Response = environment.CreateWebResourceResponse(stream, 200, "OK",
                    $"Content-Type: {asset.ContentType}; charset=utf-8\r\nX-Content-Type-Options: nosniff");
                return;
            }
        }
        e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", "");
    }

    public void RefreshDisplay()
    {
        if (!_webReady) Invalidate();
        if (_pageListening && _web is { } web) SendWebFrame(web);
    }

    void SendWebFrame(WebView2 web)
    {
        object frame;
        lock (_e.Sync) frame = CreateWebFrame();
        var json = JsonSerializer.Serialize(frame, WebJson);
        if (json == _lastFrame) return;
        try
        {
            web.CoreWebView2.PostWebMessageAsJson(json);
            _lastFrame = json;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            WebFailed(web, ex.Message);
        }
    }

    sealed record WebInput(string Action, int Number, string? Text, string? Page, int Book);

    void ReceiveWebInput(WebView2 web, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source != PageUrl) return;
        try
        {
            var json = e.WebMessageAsJson;
            if (json.Length > 2048) return;
            var input = JsonSerializer.Deserialize<WebInput>(json, WebJson);
            // A native settings dialog needs its own message loop after WebView2 returns from the callback.
            if (input != null) BeginInvoke(() => ApplyWebInput(web, input));
        }
        catch (JsonException) { }
    }

    void ApplyWebInput(WebView2 web, WebInput input)
    {
        if (web != _web) return;
        if (input.Action == "ready" && !_pageListening)
        {
            _pageListening = true;
            SendWebFrame(web);
            return;
        }
        if (input.Action == "drawn" && _pageListening && !_webReady)
        {
            _webReady = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
            bool focus = ContainsFocus;
            web.Show();
            if (focus) web.Focus();
            return;
        }
        if (!_webReady) return;
        switch (input.Action)
        {
            case "top" when input.Number is >= 0 and <= 8: TopKey(input.Number); break;
            case "soft" when input.Number is >= 0 and < 10: Softkey(input.Number); break;
            case "right" when input.Number is >= 0 and < 6: RightKey(input.Number); break;
            case "wheel" when input.Number is -1 or 1: Scroll(input.Number); break;
            case "key" when input.Text is { } key: HandleWebKey(key); break;
            case "zeit" when _pop == Pop.Zeit && input.Number is >= -1 and <= 2: _zeitField = input.Number; break;
            case "search" when _pop == Pop.Svc && input.Text is { Length: <= 256 } text:
                AppendSearch(text);
                break;
            case "list" when _pop is Pop.Dlc or Pop.Tt or Pop.Svc && input.Page == _pop.ToString():
                var list = CurrentList();
                int index = list.FindIndex(item => item.Id == input.Text);
                if (index >= 0) { _sel = index; Confirm(); }
                break;
            case "row" when _pop == Pop.None && input.Book == _webBookId:
                _e.Do(nav =>
                {
                    if (ReferenceEquals(nav.Fp, _webBook) && input.Number >= 0 && input.Number < nav.Fp?.Steps.Count)
                        nav.SetPos(input.Number);
                });
                break;
        }
        RefreshDisplay();
    }

    void HandleWebKey(string key)
    {
        var code = key switch
        {
            "ArrowUp" => Keys.Up, "ArrowDown" => Keys.Down, "ArrowLeft" => Keys.Left, "ArrowRight" => Keys.Right,
            "PageUp" => Keys.PageUp, "PageDown" => Keys.PageDown, "Enter" => Keys.Enter, "Escape" => Keys.Escape,
            "Backspace" => Keys.Back, "F11" => Keys.F11, "F5" => Keys.F5, "s" => Keys.S, "e" => Keys.E, "c" => Keys.C,
            [>= '0' and <= '9'] => Keys.D0 + (key[0] - '0'), _ => Keys.None
        };
        if (code != Keys.None) HandleKey(code);
    }

    void CheckWebStartup()
    {
        if (_web is { } web && !_webReady && Environment.TickCount64 - _webStarted > 20000)
            WebFailed(web, "Page startup timed out.");
    }

    void WebFailed(WebView2 web, string details)
    {
        if (web != _web) return;
        Trace.WriteLine($"EBuLa WebView2: {details}");
        _webFailed = true;
        RemoveWebView();
        _toast = T("WebView2 nicht verfügbar · GDI+ aktiv", "WebView2 未能启动或已中断，已切回 GDI+");
        _toastAt = DateTime.UtcNow;
        Invalidate();
        if (FindForm()?.ContainsFocus == true) Focus();
    }

    void RemoveWebView()
    {
        var web = _web;
        _web = null;
        _pageListening = _webReady = false;
        _lastFrame = null;
        if (web == null) return;
        Controls.Remove(web);
        web.Dispose();
        SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
    }
}
