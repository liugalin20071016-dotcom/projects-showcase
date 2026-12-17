// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using TswEbula.Core;
using TswEbula.Data;

namespace TswEbula.UI;

/// <summary>
/// EBuLa 面板的公共输入和旧版 GDI+ 绘制。网页宿主和帧模型见另外两个分部文件。
/// 布局和配色按原版：顶排 S/−5s/+5s/✸/◑/UD，右列 C ◀ ▶ ▲ ▼ E，屏幕下沿 10 个软键。
/// </summary>
public sealed partial class EbulaView : Control
{
    // ---- 逻辑尺寸 ----
    const float SW = 800, SH = 600;             // 屏幕
    const float FL = 40, FR = 96, FT = 76, FB = 76; // 边框
    const float TW = FL + SW + FR, TH = FT + SH + FB;
    /// <summary>整台设备的长宽比（宽/高），主窗口拖动时按它锁定。</summary>
    /// 三种样式整体比例一致（都按经典 936:752）：窄边框 880×707；现代数字 872×700，多出的高度给正文多 3 行（见 panel.css）。
    public static float Aspect { get; private set; } = TW / TH;

    public static void UpdateAspect(Settings s)
    {
        Aspect = TW / TH;
        Navigator.Lines = s.UseWebView && s.Style == "modern" ? 18 : 15;
    }
    const float BtnSize = 52;

    enum Pop { None, Dlc, Tt, Svc, Fsd, Zeit }

    readonly Engine _e;
    readonly Settings _s;
    readonly System.Windows.Forms.Timer _timer;
    Pop _pop = Pop.None;
    int _sel, _scroll;
    string _search = "";
    bool _svcGlobal;   // 车次列表是从选线路页直接搜出来的（全部线路）
    (List<(string Id, string Text, string Sub)> List, bool Global, string Search, int Sel, int Scroll, string? Dlc, int Tt)? _svcBack;
    string? _dlc; int _tt;
    List<(string Id, string Text, string Sub)> _svcList = [];
    double _zeitTemp; NavMode _zeitMode;
    int _zeitField = -1;   // 时钟页点选的字段：0 时 / 1 分 / 2 秒，-1 未选；选中后滚轮或 ▲▼ 加减

    void AdjustZeit(int d)
    {
        double step = _zeitField switch { 0 => 3600, 1 => 60, _ => 1 };
        _zeitTemp = ((_zeitTemp + d * step) % 86400 + 86400) % 86400;
    }
    int _lastVersion = -1;
    string? _toast; DateTime _toastAt; string? _lastNote; int _lastRecalSeq;
    readonly List<(RectangleF R, Action A)> _hits = [];
    float _scale = 1, _ox, _oy;

    public event Action? FullscreenRequested;
    public event Action? TopMostRequested;
    /// <summary>窗口置顶中：Top 键反色点亮。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool TopMostOn { get; set; }

    // ================= 汉化 =================
    bool Zh => _s.Lang != "de";
    string T(string de, string zh) => Zh ? zh : de;

    /// <summary>（旧接口）字体选择现在由 DS/DrawRuns 按字逐段决定，这里原样返回。</summary>
    Font Fx(Font f, string text) => f;

    static bool IsCjk(char ch) => ch >= 0x2E80;

    /// <summary>把字符串切成「中文段 / 西文段」：中文段用中文字体，英文、数字、空格和德文字母留在西文字体。</summary>
    static List<(string T, bool Cjk)> Scripts(string text)
    {
        var list = new List<(string, bool)>();
        int start = 0;
        for (int i = 1; i <= text.Length; i++)
            if (i == text.Length || IsCjk(text[i]) != IsCjk(text[start]))
            {
                list.Add((text[start..i], IsCjk(text[start])));
                start = i;
            }
        return list;
    }

    /// <summary>某一段用的字体：中文段换中文字体（字号略小，让汉字和大写字母一样高），西文段用原字体。</summary>
    Font SegFont(Font f, bool cjk) => cjk ? F(f.Size * 0.92f, f.Style, CjkFont) : f;

    float MeasureMixed(Graphics g, string text, Font f) =>
        Scripts(text).Sum(seg => g.MeasureString(seg.T, SegFont(f, seg.Cjk), 4000, SfMeasure).Width);

    /// <summary>
    /// 拼字体画字：中文和西文各用各的字体，排在同一条基线上；放不下就整体缩小。
    /// 竖直方向：Center = 大写字母/汉字在格子里视觉居中，Near = 顶对齐。
    /// </summary>
    void DS(Graphics g, string text, Font f, Brush b, RectangleF r, StringFormat sf)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (!text.Any(IsCjk)) { g.DrawString(text, f, b, r, sf); return; }
        float w = MeasureMixed(g, text, f);
        if (w > r.Width && w > 0)
        {
            f = F(Math.Max(10, (float)Math.Floor(f.Size * r.Width / w * 2) / 2), f.Style, f.FontFamily.Name);
            w = MeasureMixed(g, text, f);
        }
        float bl = sf.LineAlignment switch
        {
            StringAlignment.Near => r.Y + Asc(f),
            StringAlignment.Far => r.Bottom - f.Size * 0.25f,
            _ => r.Y + r.Height / 2 + f.Size * 0.35f,
        };
        float x = sf.Alignment switch
        {
            StringAlignment.Far => r.Right - w,
            StringAlignment.Center => r.X + (r.Width - w) / 2,
            _ => r.X,
        };
        var clip = g.Clip; g.SetClip(r with { Y = r.Y - 4, Height = r.Height + 8 }, System.Drawing.Drawing2D.CombineMode.Intersect);
        foreach (var seg in Scripts(text))
        {
            var sfnt = SegFont(f, seg.Cjk);
            g.DrawString(seg.T, sfnt, b, x, bl - Asc(sfnt), SfMeasure);
            x += g.MeasureString(seg.T, sfnt, 4000, SfMeasure).Width;
        }
        g.Clip = clip;
    }

    /// <summary>
    /// 地点栏的信号/运营点缩写翻成中文。只翻类型词，编号、名字、公里数原样保留，不确定的不翻。
    /// </summary>
    /// <summary>站名是专有名词不翻；只有数据里把信号缩写填进站名栏的（如「Zsig」）才翻。</summary>
    (string Text, string Abbr) StationText(string st)
    {
        var t = st.Trim();
        return t is "Esig" or "Asig" or "Zsig" or "Bksig" or "Sbk" or "Bü" or "BÜ" ? Loc(t) : (st, "");
    }

    /// <summary>
    /// 地点栏缩写 → 中文（按 DB 规章里的本义，对到中国铁路的对应叫法）。
    /// 只翻类型词：编号、名字、公里数原样保留；原缩写另外用小字写在右边，方便和原版/游戏对照。
    /// 不在表里、或者拿不准意思的，原样显示。
    /// 花括号里的是类型词（信号机、道口、车场…），画成小字；外面的是要一眼认出的部分（进站/出站、名字、编号）。
    /// </summary>
    static readonly (string Head, string Zh)[] LocTable =
    [
        // 主信号
        ("Esig", "进站{信号机}"),            // Einfahrsignal
        ("Asig", "出站{信号机}"),            // Ausfahrsignal
        ("Zsig", "进路{信号机}"),            // Zwischensignal：站内把进站和出站之间分段的主信号
        ("Bksig", "通过{信号机}"),           // Blocksignal（闭塞分区的主信号）
        ("Sbk", "通过{信号机}"),             // Selbstblocksignal（自动闭塞），后面是信号机编号
        ("Sbl", "通过{信号机}"),
        ("ES", "进站{信号机}"), ("AS", "出站{信号机}"), ("ZS", "进路{信号机}"),   // 奥地利写法
        // 预告信号
        ("Evsig", "进站{预告信号机}"), ("Avsig", "出站{预告信号机}"), ("Bvsig", "通过{预告信号机}"),
        // 调车/防护
        ("Ls", "调车{信号机}"),              // Lichtsperrsignal
        ("Sh", "防护{信号}"),                // Schutzsignal
        // 标志
        ("Ne 1", "梯形牌"), ("Ne1", "梯形牌"),          // Trapeztafel：无进站信号机时的停车位置标
        ("Zs2v", "进路{预告表示器}"), ("Zs2", "进路{表示器}"), // Richtungs(vor)anzeiger
        ("BÜ", "{道口}"), ("Bü", "{道口}"),                  // Bahnübergang，后面是道口 km
        // 运营点
        ("Abzw", "{线路所}"),                // Abzweigstelle：区间分岔点
        ("Üst", "{渡线所}"),                 // Überleitstelle：区间渡线（可转到另一线）
        ("Ült", "{渡线}"),                   // Überleitung
        ("Bft", "{车场}"),                   // Bahnhofsteil：车站的一部分
        ("Anst", "{专用线接轨点}"),          // Anschlussstelle
        ("Bk", "{闭塞分区所}"),              // Blockstelle
    ];

    (string Text, string Abbr) Loc(string s)
    {
        if (!Zh) return (s, "");
        var t = s.Trim();
        // 复合写法
        if (t == "Esig ->") return ("进站{信号机} →", "Esig");
        if (t == "Ls ->") return ("调车{信号机} →", "Ls");
        if (t == "Asig / Zsig") return ("出站/进路{信号机}", "Asig/Zsig");
        if (t == "Evsig, Asig") return ("进站{预告}/出站{信号机}", "Evsig, Asig");
        foreach (var (h, z) in LocTable)
            if (t == h || t.StartsWith(h + " ") || (h.Length >= 3 && t.StartsWith(h) && t.Length > h.Length && char.IsDigit(t[h.Length])))
            {
                var rest = t[h.Length..].Trim();
                return ((z + " " + rest).Trim(), h);
            }
        return (s, "");
    }
    public event Action? SettingsRequested;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Night { get => _s.Night; set { _s.Night = value; RefreshDisplay(); } }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Dark { get => _s.Dark; set { _s.Dark = value; RefreshDisplay(); } }

    public EbulaView(Engine engine, Settings settings)
    {
        _e = engine; _s = settings;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        _timer = new System.Windows.Forms.Timer { Interval = 200 };
        _timer.Tick += (_, _) =>
        {
            CheckWebStartup();
            int v, recalSeq; string? note, recalNote; bool recalRunning;
            lock (_e.Sync) { v = DisplayKey(); note = _e.MatchNote; recalSeq = _e.RecalSeq; recalNote = _e.RecalNote; recalRunning = _e.Recalibrating; }
            if (note != _lastNote) { _lastNote = note; if (note != null) { _toast = note; _toastAt = DateTime.UtcNow; } }
            // 重新校准：进行中一直挂着「正在重新校准…」（压住中途的匹配提示），完成后弹一次结果
            if (recalSeq != _lastRecalSeq || recalRunning)
            {
                _lastRecalSeq = recalSeq;
                if (recalNote != null) { _toast = recalNote; _toastAt = DateTime.UtcNow; }
            }
            if (_toast != null && DateTime.UtcNow - _toastAt > TimeSpan.FromSeconds(7)) { _toast = null; v = -2; }
            if (v != _lastVersion) { _lastVersion = v; RefreshDisplay(); }
        };
        _timer.Start();
    }

    /// <summary>屏幕上能看到的东西的指纹：只有它变了才重画（遥测 5 Hz 进来，但大多数帧画面不变）。</summary>
    int DisplayKey()
    {
        var n = _e.Nav;
        var h = new HashCode();
        h.Add(n.Pos); h.Add(n.ListPos); h.Add(n.DelayString); h.Add(n.Mode); h.Add(n.Scrolled);
        h.Add(n.UseFusion); if (n.Mode == NavMode.Gps && n.UseFusion) h.Add(n.Fusion.DisplayKey());
        h.Add((int)_e.Clock.Now); h.Add(_e.Clock.Paused); h.Add(_e.LaText); h.Add(_e.ServiceId); h.Add(_e.GegenGleis); h.Add(_e.GntActive);
        h.Add(_e.Sim != null); h.Add(_e.Live.Connected); h.Add(_e.Live.Status); h.Add(_e.Store.Routes.Count);
        h.Add(_e.RecalSeq); h.Add(_e.Recalibrating);
        return h.ToHashCode();
    }

    // ================= 颜色和字体 =================
    Color ScreenBg => Dark ? C("#101010") : C("#eaeaea");
    Color ScreenFg => Dark ? C("#eaeaea") : C("#101010");
    /// <summary>临时限速（La）的底色。</summary>
    Color LaColor => Dark ? C("#a34f00") : C("#ff9a1f");
    /// <summary>La 速度线和字的颜色（比底色亮一档）。</summary>
    Color LaLine => Dark ? C("#ff9a1f") : C("#c05a00");
    Color StatusBg => Dark ? C("#001fcc") : C("#fff3cc");
    Color BtnFg => Night ? C("#ffa12e") : C("#efefef");
    Color BtnBg => Night ? C("#000000") : C("#2e2e2e");
    Color FrameBg => Night ? C("#000000") : C("#434343");
    static Color C(string hex) => ColorTranslator.FromHtml(hex);

    readonly Dictionary<(float, FontStyle, string), Font> _fonts = [];
    /// <summary>
    /// 界面字体：默认 Cascadia Mono（Windows Terminal / PowerShell 的默认字体），设置里可换；没装就退回 Consolas → Arial。
    /// 传 "Arial" / "Arial Narrow" 的地方都映射到这个字体（窄体用小一号代替）。中文另由 Fx 换成雅黑补字。
    /// </summary>
    string UiFont => _uiFont ??= new[] { _s.FontName, "Cascadia Mono", "Consolas", "Arial" }
        .First(n => !string.IsNullOrWhiteSpace(n) && FontInstalled(n));
    string? _uiFont;
    /// <summary>字体是否装了：中文字体在系统列表里常登记成中文名（鸿蒙黑体），所以直接按名字建一次试试。</summary>
    public static bool FontInstalled(string name)
    {
        try { using var ff = new FontFamily(name); return true; } catch (ArgumentException) { return false; }
    }
    /// <summary>中文字体：默认思源黑体 CN Medium，没装就退回鸿蒙黑体、微软雅黑。</summary>
    string CjkFont => _cjkFont ??= new[] { _s.CjkFontName, "Source Han Sans CN Medium", "Source Han Sans SC", "HarmonyOS Sans SC", "Microsoft YaHei UI" }
        .First(n => !string.IsNullOrWhiteSpace(n) && FontInstalled(n));
    string? _cjkFont;

    static float Asc(Font f) => f.Size * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style);

    /// <summary>按基线画字：文字的基线落在 baseline 上（水平对齐照 sf）。混排字体、上下标都靠它对齐。</summary>
    static void DrawOnBase(Graphics g, string text, Font f, Brush b, RectangleF r, float baseline, StringFormat sf)
    {
        if (text.Length == 0) return;
        using var s2 = (StringFormat)sf.Clone();
        s2.LineAlignment = StringAlignment.Near;
        g.DrawString(text, f, b, new RectangleF(r.X, baseline - Asc(f), r.Width, f.GetHeight(g) + 2), s2);
    }

    /// <summary>行基线：真实 EBuLa 的字是「坐」在每行下面那条线上的，不是悬在格子正中。</summary>
    static float RowBase(float top, float rowH) => top + rowH - Math.Max(5, rowH * 0.2f);

    static readonly StringFormat SfMeasure = new(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces };

    /// <summary>
    /// 画带小字的地点名：「进路{信号机}」→ 进路 大字、信号机 小字，同一条基线。
    /// 每段按内容挑字体（中文用中文字体，编号/德文名用西文字体）；整体放不下就一起缩小。
    /// </summary>
    void DrawRuns(Graphics g, string text, Font baseFont, Brush b, RectangleF r, float bl)
    {
        if (text.Length == 0) return;
        var runs = new List<(string T, bool Small)>();
        int pos = 0;
        while (pos < text.Length)
        {
            int o = text.IndexOf('{', pos);
            if (o < 0) { runs.Add((text[pos..], false)); break; }
            if (o > pos) runs.Add((text[pos..o], false));
            int c = text.IndexOf('}', o);
            if (c < 0) { runs.Add((text[(o + 1)..], true)); break; }
            runs.Add((text[(o + 1)..c], true));
            pos = c + 1;
        }
        // 再按中/西文切一次：每小段各用各的字体
        runs = runs.SelectMany(run => Scripts(run.T).Select(sg => (sg.T, run.Small))).ToList();
        Font FontOf((string T, bool Small) run, float scale) =>
            SegFont(F(Math.Max(10, baseFont.Size * scale * (run.Small ? 0.72f : 1f)), run.Small ? FontStyle.Regular : baseFont.Style), run.T.Length > 0 && IsCjk(run.T[0]));
        float Width(float scale) => runs.Sum(run => g.MeasureString(run.T, FontOf(run, scale), 4000, SfMeasure).Width);
        float sc = 1f, w = Width(1f);
        if (w > r.Width) { sc = Math.Max(0.6f, r.Width / w); w = Width(sc); }
        float x = r.X;
        var clip = g.Clip; g.SetClip(r with { Y = r.Y - 4, Height = r.Height + 8 }, System.Drawing.Drawing2D.CombineMode.Intersect);
        foreach (var run in runs)
        {
            var f = FontOf(run, sc);
            g.DrawString(run.T, f, b, x, bl - Asc(f), SfMeasure);
            x += g.MeasureString(run.T, f, 4000, SfMeasure).Width;
        }
        g.Clip = clip;
    }

    public void ReloadFont() { _uiFont = null; _cjkFont = null; foreach (var f in _fonts.Values) f.Dispose(); _fonts.Clear(); Invalidate(); }

    /// <summary>放不下就缩小字号（最小 minSize），再放不下才省略号截断。</summary>
    Font Fit(Graphics g, string text, Font f, float width, float minSize)
    {
        if (text.Length == 0) return f;
        float w = (text.Any(IsCjk) ? MeasureMixed(g, text, f) : g.MeasureString(text, f, 4000, SfL).Width) + 2;
        if (w <= width) return f;
        float size = Math.Max(minSize, (float)Math.Floor(f.Size * width / w * 2) / 2);
        return F(size, f.Style, f.FontFamily.Name);
    }

    Font F(float size, FontStyle st = FontStyle.Regular, string fam = "Arial")
    {
        if (fam == "Arial Narrow") { fam = UiFont; size *= 0.88f; }
        else if (fam == "Arial") fam = UiFont;
        if (!_fonts.TryGetValue((size, st, fam), out var f)) _fonts[(size, st, fam)] = f = new Font(fam, size, st, GraphicsUnit.Pixel);
        return f;
    }

    static readonly StringFormat SfL = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
    static readonly StringFormat SfR = new() { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
    static readonly StringFormat SfC = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

    // ================= 绘制 =================
    protected override void OnPaint(PaintEventArgs pe)
    {
        if (_webReady) return;
        var g = pe.Graphics;
        g.Clear(FrameBg);
        _scale = Math.Min(Width / TW, Height / TH);
        _ox = (Width - TW * _scale) / 2; _oy = (Height - TH * _scale) / 2;
        g.TranslateTransform(_ox, _oy);
        g.ScaleTransform(_scale, _scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;  // LCD 上最清楚
        _hits.Clear();
        _repeatable.Clear();
        lock (_e.Sync)
        {
            DrawFrame(g);
            var st = g.Save();
            g.TranslateTransform(FL, FT);
            g.SetClip(new RectangleF(0, 0, SW, SH));
            DrawScreen(g);
            g.Restore(st);
        }
    }

    void Button(Graphics g, RectangleF r, string label, Action? a, float fontSize = 17, bool lit = false)
    {
        using var path = Round(r, 9);
        using var bg = new SolidBrush(lit ? BtnFg : BtnBg);
        g.FillPath(bg, path);
        using var pen = new Pen(BtnFg, 4);
        g.DrawPath(pen, path);
        if (label.Length > 0)
            using (var b = new SolidBrush(lit ? BtnBg : BtnFg))
                DS(g, label, Fx(F(fontSize, FontStyle.Bold, label.Length == 1 && label[0] > 0x2000 && label[0] < 0x2E80 ? "Segoe UI Symbol" : "Arial"), label), b, new RectangleF(r.X + 5, r.Y + 4, r.Width - 8, r.Height - 8), new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near });
        if (a != null) _hits.Add((Offset(r, 0, 0), a));
    }

    static RectangleF Offset(RectangleF r, float dx, float dy) => new(r.X + dx, r.Y + dy, r.Width, r.Height);

    static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    void DrawFrame(Graphics g)
    {
        // 顶排 9 个（位置按帮助页：S 第 2，✸ 第 7，◑ 第 8，UD 第 9）
        var top = TopLabels();
        float gap = (SW - 9 * BtnSize) / 8;
        for (int i = 0; i < 9; i++)
        {
            int k = i;
            Button(g, new RectangleF(FL + i * (BtnSize + gap), (FT - BtnSize) / 2, BtnSize, BtnSize), top[i], () => TopKey(k), top[i].Length > 2 ? 15 : 19,
                lit: i == 0 && TopMostOn || i == 5 && _e.Recalibrating);
        }

        // 右列：C ◀ ▶ ▲ ▼ E
        string[] right = ["C", "◀", "▶", "▲", "▼", "E"];
        float rgap = (SH - 6 * BtnSize) / 5;
        for (int i = 0; i < 6; i++)
        {
            int k = i;
            Action act = () => RightKey(k);
            if (i is >= 1 and <= 4) _repeatable.Add(act);   // ◀▶▲▼ 按住连续动
            Button(g, new RectangleF(FL + SW + (FR - BtnSize) / 2, FT + i * (BtnSize + rgap), BtnSize, BtnSize), right[i], act, i is >= 1 and <= 4 ? 24 : 21);
        }

        // 屏幕下沿的 10 个硬键（对着软键）
        for (int i = 0; i < 10; i++)
        {
            int k = i;
            var cell = SoftkeyCell(i);
            Button(g, new RectangleF(FL + cell.X + (cell.Width - BtnSize) / 2, FT + SH + (FB - BtnSize) / 2, BtnSize, BtnSize), ((i + 1) % 10).ToString(), () => Softkey(k), 15);
        }
        // 屏幕外框
        using var pen = new Pen(Color.Black, 3);
        g.DrawRectangle(pen, FL - 1.5f, FT - 1.5f, SW + 3, SH + 3);
    }

    static RectangleF SoftkeyCell(int i)
    {
        // 10 列，每列 8%，均匀分布
        float w = SW * 0.08f, gap = (SW - 10 * w) / 11;
        return new RectangleF(gap + i * (w + gap), 0, w, 0);
    }

    // 屏幕分区
    const float HKopf = 36, HVor = 28, HStatus = 34, HSoft = 44;
    static float HFahr => SH - HKopf - HVor - HStatus - HSoft;

    void DrawScreen(Graphics g)
    {
        var fg = ScreenFg;
        using var bgB = new SolidBrush(ScreenBg);
        using var fgB = new SolidBrush(fg);
        using var pen2 = new Pen(fg, 2);
        g.FillRectangle(bgB, 0, 0, SW, SH);
        var fp = _e.Fp;
        var nav = _e.Nav;

        // ---- Kopfzeile：车次 | 线路 | 日期 | 时钟 ----
        float[] kw = [SW * .15f, SW - SW * .15f - SW * .20f - SW * .17f, SW * .20f, SW * .17f];
        var kt = HeaderText(fp);
        float x = 0;
        for (int i = 0; i < 4; i++)
        {
            var r = new RectangleF(x, 0, kw[i], HKopf);
            if (i == 3 && _e.Clock.Paused) g.FillRectangle(Brushes.Red, r);
            g.DrawRectangle(pen2, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
            var font = Fit(g, kt[i], F(22, FontStyle.Bold), kw[i] - 12, 14);
            DS(g, kt[i], font, fgB, Inset(r, 6, 0), SfL);
            x += kw[i];
        }

        // ---- Vorschauzeile：下一降速 | La | 下一停站 ----
        float y = HKopf;
        var vr = new RectangleF(0, y, SW, HVor);
        g.DrawRectangle(pen2, vr.X + 1, vr.Y, vr.Width - 2, vr.Height);
        if (fp != null)
        {
            var (a, halt) = PreviewText(fp, nav);
            var fb = Fx(F(16, FontStyle.Bold), halt + a);
            float wa = a.Length > 0 ? g.MeasureString(a, fb).Width + 14 : 0;
            float wc = g.MeasureString(halt, fb).Width + 14;
            if (a.Length > 0)
            {
                DS(g, a, fb, fgB, new RectangleF(4, y, wa, HVor), SfL);
                using var p4 = new Pen(fg, 4); g.DrawLine(p4, wa, y, wa, y + HVor);
            }
            var mid = new RectangleF(wa + 2, y + 2, SW - wa - wc - 4, HVor - 4);
            if (_e.LaText.Length > 0)
            {
                using (var lb = new SolidBrush(LaColor)) g.FillRectangle(lb, mid);
                DS(g, _e.LaText, Fit(g, _e.LaText, fb, mid.Width - 6, 11), fgB, mid, SfC);
            }
            using (var p4 = new Pen(fg, 4)) g.DrawLine(p4, SW - wc, y, SW - wc, y + HVor);
            DS(g, halt, fb, fgB, new RectangleF(SW - wc + 6, y, wc - 6, HVor), SfL);
        }
        y += HVor;

        // ---- Fahrplan ----
        var fr = new RectangleF(0, y, SW, HFahr);
        g.DrawRectangle(pen2, 1, y, SW - 2, HFahr);
        if (_pop == Pop.None) DrawFahrplan(g, fr, fp, nav);
        else DrawPopup(g, fr);
        y += HFahr;

        // ---- Statuszeile ----
        var sr = new RectangleF(0, y, SW * .70f, HStatus);
        using (var sb = new SolidBrush(StatusBg)) g.FillRectangle(sb, sr);
        g.DrawLine(pen2, 0, y + 1, sr.Width, y + 1);
        g.DrawLine(pen2, sr.Right, y, sr.Right, y + HStatus);
        float[] sw = [.24f, .10f, .17f, .11f, .16f, .22f];
        var stx = StatusText(nav);
        x = 5;
        var sfont = F(18, FontStyle.Bold);
        using (var stFg = new SolidBrush(Dark ? C("#eaeaea") : C("#101010")))
            for (int i = 0; i < 6; i++)
            {
                float w = (sr.Width - 10) * sw[i];
                DS(g, stx[i], Fx(sfont, stx[i]), stFg, new RectangleF(x, y + 2, w, HStatus - 2), i == 5 ? SfR : SfL);
                x += w;
            }
        g.DrawString("ESF", sfont, fgB, new RectangleF(sr.Right + 8, y + 2, 50, HStatus - 2), SfL);
        if (nav.Mode == NavMode.Gps && fp != null)
        {
            string badge = nav.UseFusion ? nav.Fusion.StatusSummary(Zh) : T("Orig", "原版");
            bool warn = nav.UseFusion && nav.Fusion.HasWarning;
            Color badgeCol = warn ? (Dark ? C("#ff9e44") : C("#b84300")) : (Dark ? C("#a6b4cc") : C("#4a4a4a"));
            using var bb = new SolidBrush(badgeCol);
            float bw = SW - (sr.Right + 58) - 6;
            var bf = Fit(g, badge, F(13, warn ? FontStyle.Bold : FontStyle.Regular), bw, 10);
            DS(g, badge, bf, bb, new RectangleF(sr.Right + 58, y + 3, bw, HStatus - 4), SfR);
        }
        y += HStatus;

        // ---- Softkeyzeile ----
        var kr = new RectangleF(0, y, SW, HSoft);
        using (var kb = new SolidBrush(C("#9da0ae"))) g.FillRectangle(kb, kr);
        g.DrawLine(Pens.Black, 0, y, SW, y);
        var labels = SoftLabels();
        for (int i = 0; i < 10; i++)
        {
            var c = SoftkeyCell(i);
            var r = new RectangleF(c.X, y + 6, c.Width, HSoft - 12);
            if (labels[i].Length == 0) continue;
            g.DrawLine(Pens.White, r.Left, r.Top, r.Right, r.Top);
            g.DrawLine(Pens.White, r.Left, r.Top, r.Left, r.Bottom);
            g.DrawLine(Pens.Black, r.Right, r.Top, r.Right, r.Bottom);
            g.DrawLine(Pens.Black, r.Left, r.Bottom, r.Right, r.Bottom);
            DS(g, labels[i], Fx(F(15, FontStyle.Bold), labels[i]), Brushes.Black, r, SfC);
            int k = i;
            _hits.Add((new RectangleF(FL + r.X, FT + r.Y, r.Width, r.Height), () => Softkey(k)));
        }

        // 提示条（自动匹配结果等）
        if (_toast != null)
        {
            var tr = new RectangleF(40, HKopf + HVor + 8, SW - 80, 30);
            using var tb = new SolidBrush(Color.FromArgb(230, 40, 40, 40));
            g.FillRectangle(tb, tr);
            DS(g, _toast, F(15, FontStyle.Bold), Brushes.White, Inset(tr, 8, 0), SfC);
        }
    }

    static RectangleF Inset(RectangleF r, float dx, float dy) => new(r.X + dx, r.Y + dy, r.Width - 2 * dx, r.Height - 2 * dy);
    static readonly NumberFormatInfo De = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = "." };
    static string Km(double km) => km.ToString("0.0##", De);

    static string NextStopBeyondWindow(Fahrplan fp, Navigator nav)
    {
        for (int i = nav.ListPos + Navigator.Lines; i < fp.Steps.Count; i++)
            if (fp.Steps[i].IsStop) return fp.Steps[i].P.Station ?? fp.Steps[i].Stop?.Def.Station ?? "";
        return "";
    }

    // 列宽（原版比例）：速度条 14% | V 6% | km 10% | 左符号 5% | 线 2% | 右符号 5% | 地点 * | 坡度 4% | 到 14% | 发 11%
    static readonly float[] Cols = [.14f, .06f, .10f, .05f, .02f, .05f, 0, .04f, .14f, .11f];

    void DrawFahrplan(Graphics g, RectangleF area, Fahrplan? fp, Navigator nav)
    {
        var fg = ScreenFg;
        using var fgB = new SolidBrush(fg);
        if (fp == null || fp.Steps.Count == 0)
        {
            DrawIdle(g, area);
            return;
        }
        float rowH = area.Height / Navigator.Lines;
        float rest = 1 - Cols.Sum();
        var cw = Cols.Select(c => c == 0 ? rest * SW : c * SW).ToArray();
        var cx = new float[cw.Length + 1];
        for (int i = 0; i < cw.Length; i++) cx[i + 1] = cx[i] + cw[i];

        using var pen1 = new Pen(fg, 1);
        // 方头线帽：每行的竖线上下各多出半个线宽，和上下行的线叠住，行与行之间不留浅色接缝；台阶横线也正好包住竖线外沿
        using var pen2 = new Pen(fg, 2) { StartCap = LineCap.Square, EndCap = LineCap.Square };
        using var pen4 = new Pen(fg, 4) { StartCap = LineCap.Square, EndCap = LineCap.Square };
        int listPos = nav.ListPos;
        var steps = fp.Steps;
        // 字体：照真实 EBuLa —— 无衬线、大部分常规体，只有站名/限速/时刻加粗；字号尽量大
        var fBold = F(21, FontStyle.Bold);
        var fNorm = F(20);
        var fSmall = F(15);
        var fTiny = F(14);

        for (int k = 0; k < Navigator.Lines; k++)
        {
            int si = listPos + k;
            float top = area.Bottom - (k + 1) * rowH;
            var rr = new RectangleF(0, top, SW, rowH);
            if (si >= steps.Count) continue;
            var s = steps[si];
            var p = s.P;
            int idx = si;
            float bl = RowBase(top, rowH);
            _hits.Add((new RectangleF(FL + rr.X + cx[2], FT + rr.Y, SW - cx[2], rowH), () => _e.Do(n => n.SetPos(idx))));

            // 限速阶梯线（真实 EBuLa：一条竖线，越靠右越快；变化处画横线）
            float VX(int v) => cx[0] + 8 + (cw[0] - 16) * Math.Clamp(v, 0, fp.MaxV) / fp.MaxV;

            // 临时限速（La）：在阶梯图里画成「降下来的那一截」——
            // La 速度处一条橙色竖线，它和常规限速线之间铺橙色（终点还不知道时画斜线）；行之间多铺半像素，免得接缝透黑。
            double m0 = s.CumM, m1 = si + 1 < steps.Count ? steps[si + 1].CumM : s.CumM + 1;
            var laHere = _e.La.Where(la => LaOverlaps(la, m0, m1)).ToList();
            foreach (var la in laHere)
            {
                float xa = VX(la.V), xb = s.SpeedStep > la.V ? VX(s.SpeedStep) : xa;
                if (xb > xa + 2)
                {
                    using Brush lb = la.EndKnown ? new SolidBrush(LaColor) : new HatchBrush(HatchStyle.WideUpwardDiagonal, LaColor, Color.Transparent);
                    g.FillRectangle(lb, xa, top - 0.5f, xb - xa, rowH + 1);
                }
            }

            // 变化点：一条 2px 横线贯穿限速图，上下两段竖线都停在横线上下沿（和网页版一致，不画粗台阶、不穿线）；
            // 没有变化的行界上下各多铺半像素，免得行与行之间透出浅色接缝
            if (s.SpeedChange) g.DrawLine(pen2, cx[0] + 1, top + rowH, cx[2] - 1, top + rowH);
            if (s.SpeedStep > 0)
            {
                float vx = VX(s.SpeedStep);
                bool changeAbove = si + 1 < steps.Count && steps[si + 1].SpeedChange;
                float y0 = changeAbove ? top + 1 : top - 0.5f;
                float y1 = s.SpeedChange ? top + rowH - 1 : top + rowH + 0.5f;
                g.FillRectangle(fgB, MathF.Round(vx) - 2, y0, 4, y1 - y0);   // 左右沿落在整像素上，不发虚
            }
            // V
            if (s.SpeedChange)
            {
                DrawOnBase(g, s.SpeedStep.ToString(), Fit(g, "000", fBold, cw[1] - 4, 14), fgB, new RectangleF(cx[1] - 10, top, cw[1] + 8, rowH), bl, SfR);
            }
            else if (k == 0)
            {
                // 窗口最下面一行没有变化点：重复当前限速（黄底）
                float capH = fBold.Size * 0.72f;
                var rp = new RectangleF(cx[1] + 3, bl - capH - 4, cw[1] - 8, capH + 8);
                using (var yb = new SolidBrush(Dark ? C("#001fcc") : C("#fff000"))) g.FillRectangle(yb, rp);
                DrawOnBase(g, s.SpeedStep.ToString(), Fit(g, "000", fBold, cw[1] - 4, 14), fgB, new RectangleF(cx[1] - 10, top, cw[1] + 8, rowH), bl, SfR);
            }
            // La 的速度线、起止横线、起点行的「La 60」字样画在常规阶梯线上面
            foreach (var la in laHere)
            {
                float xa = VX(la.V), xb = s.SpeedStep > la.V ? VX(s.SpeedStep) : xa;
                bool startRow = la.StartM >= m0, endRow = la.EndKnown && la.DrawEndM < m1;
                using var lp = new Pen(LaLine, 4) { StartCap = LineCap.Square, EndCap = LineCap.Square };
                using var lpd = new Pen(LaLine, 4) { DashPattern = [1f, 0.75f] };
                g.DrawLine(la.EndKnown ? lp : lpd, xa, startRow ? top + rowH : top + rowH + 0.5f, xa, endRow ? top : top - 0.5f);
                // 起点：本行下沿从常规限速线拐进来；终点：本行上沿拐回去（和常规阶梯线一样直角相接）
                if (startRow && xb > xa) g.DrawLine(lp, xa, top + rowH, xb, top + rowH);
                if (endRow && xb > xa) g.DrawLine(lp, xa, top, xb, top);
                if (startRow)
                {
                    // 「La 60」做成实心橙色小牌，贴本行左边，字基线和本行其他字对齐；橙线从牌子后面过
                    string lt = "La " + la.V;
                    var typo = StringFormat.GenericTypographic;
                    var lf = Fit(g, lt, F(15, FontStyle.Bold), Math.Max(30, xb - 4 - (cx[0] + 4) - 8), 11);
                    float tw = g.MeasureString(lt, lf, 1000, typo).Width, capH = lf.Size * 0.72f;
                    var tag = new RectangleF(cx[0] + 4, bl - capH - 4, tw + 8, capH + 8);
                    using (var tb = new SolidBrush(LaColor)) g.FillRectangle(tb, tag);
                    using (var tp = new Pen(LaLine, 1.5f)) g.DrawRectangle(tp, tag.X, tag.Y, tag.Width, tag.Height);
                    using var lbr = new SolidBrush(Dark ? C("#ffffff") : C("#101010"));
                    g.DrawString(lt, lf, lbr, tag.X + 4, bl - Asc(lf), typo);
                }
            }
            g.DrawLine(pen2, cx[2] - 1, top, cx[2] - 1, top + rowH);
            // km
            g.DrawLine(pen2, cx[2] + 1, top, cx[2] + 1, top + rowH);
            DrawKm(g, s.Km, fNorm, fTiny, fgB, new RectangleF(cx[2], top, cw[2] - 6, rowH), bl);
            if (s.Row.Jump || s.Row.LineChange != null) g.DrawLine(pen2, cx[2], top + rowH - 1, cx[3], top + rowH - 1);
            // 线路示意：单线右边一道，双线两道；走的那条加粗
            float tx0 = cx[4], tx1 = cx[5];
            if (s.Row.DoubleTrack)
            {
                g.DrawLine(_e.GegenGleis ? pen4 : pen2, tx0, top, tx0, top + rowH);
                g.DrawLine(_e.GegenGleis ? pen2 : pen4, tx1, top, tx1, top + rowH);
            }
            else g.DrawLine(pen4, tx1, top, tx1, top + rowH);
            // 隧道：线两侧的短粗段
            if (s.Row.InTunnel || p.TunnelStart || p.TunnelEnd)
            {
                float y0 = p.TunnelEnd ? top + rowH / 2 : top, y1 = p.TunnelStart ? top + rowH / 2 : top + rowH;
                using var tp = new Pen(fg, 5) { DashPattern = [1.2f, 0.6f] };
                g.DrawLine(tp, cx[3] + 4, y0, cx[3] + 4, y1);
                g.DrawLine(tp, cx[6] - 4, y0, cx[6] - 4, y1);
                if (p.TunnelStart) g.DrawLine(pen2, cx[3] + 1, top + rowH / 2, cx[6] - 1, top + rowH / 2);
                if (p.TunnelEnd) g.DrawLine(pen2, cx[3] + 1, top + rowH / 2, cx[6] - 1, top + rowH / 2);
            }
            // 符号（正线画右边，对向线画左边）
            if (p.Sign != null)
            {
                var symR = _e.GegenGleis && s.Row.DoubleTrack ? new RectangleF(cx[3], top, cw[3], rowH) : new RectangleF(cx[5], top, cw[5], rowH);
                DrawSign(g, p.Sign, Inset(symR, 2, 3), fg);
            }
            // 地点
            var lr = new RectangleF(cx[6] + 6, top, cw[6] - 10, rowH);
            g.DrawLine(pen1, cx[6], top + rowH - 0.5f, cx[7], top + rowH - 0.5f);
            string text; Font tf;
            string abbr = "";
            if (p.Station != null) { (text, abbr) = StationText(p.Station); tf = fBold; }
            else if (p.Location != null) { (text, abbr) = Loc(p.Location); tf = fNorm; }
            else if (s.Row.LineChange != null) { text = T("Strecke ", "线路 ") + s.Row.Track.TrimEnd('R', 'r'); tf = fSmall; }
            else { text = ""; tf = fNorm; }
            // 右侧小字：信号显示代码（E60 等）/ Zs 2 方向字母，保持原样；没有时写原缩写
            string right = p.SignalSpeed ?? (p.Zs2 ? "Zs 2" + (p.Zs2Dir != null ? " " + p.Zs2Dir : "") : abbr);
            float rw = right.Length > 0 ? g.MeasureString(right, fSmall).Width + 4 : 0;
            DrawRuns(g, text, tf, fgB, new RectangleF(lr.X, lr.Y, lr.Width - rw - 2, lr.Height), bl);
            if (rw > 0) DrawOnBase(g, right, fSmall, fgB, lr, bl, SfR);
            // 坡度
            if (p.Gradient.HasValue) DrawOnBase(g, p.Gradient.Value.ToString(), fSmall, fgB, new RectangleF(cx[7], top, cw[7] - 2, rowH), bl, SfR);
            // 到 / 发
            g.DrawLine(pen4, cx[8], top, cx[8], top + rowH);
            g.DrawLine(pen4, cx[9], top, cx[9], top + rowH);
            DrawTime(g, s.Arr, fBold, fTiny, fgB, new RectangleF(cx[8], top, cw[8] - 8, rowH), bl);
            DrawTime(g, s.Dep, s.Arr.Length > 0 ? fBold : fNorm, fTiny, fgB, new RectangleF(cx[9], top, cw[9] - 8, rowH), bl);

            // 位置标记 ◆
            // 用多边形画，不用「◆」字符（字形不在字身正中，会歪）：中心压在限速栏和公里栏的分界线上，
            // 上下对准本行公里数字的中间；外圈描一道屏幕底色，和底下的竖线分开
            if (si == nav.Pos)
            {
                float mx = cx[2], my = bl - fNorm.Size * 0.72f / 2, d = 10;
                var dia = new[] { new PointF(mx, my - d), new PointF(mx + d, my), new PointF(mx, my + d), new PointF(mx - d, my) };
                using (var halo = new Pen(ScreenBg, 3) { LineJoin = LineJoin.Miter }) g.DrawPolygon(halo, dia);
                g.FillPolygon(fgB, dia);
            }
        }
        // 翻页时提示
        if (nav.Scrolled)
            g.DrawString("◀▶ 10 s", fSmall, fgB, new RectangleF(cx[0] + 4, area.Y + 4, 100, 18), SfL);
    }

    /// <summary>km：整数部分正常字号，小数位缩小下沉（真实 EBuLa 的写法，扫一眼就能看清公里数）。</summary>
    static void DrawKm(Graphics g, double km, Font big, Font small, Brush b, RectangleF r, float bl)
    {
        var txt = km.ToString("0.0##", De);
        int c = txt.IndexOf(',');
        // 逗号留在大字里，避免 5,4 看成 54
        string ip = c < 0 ? txt : txt[..(c + 1)], dp = c < 0 ? "" : txt[(c + 1)..];
        var sf = StringFormat.GenericTypographic;
        float wd = dp.Length > 0 ? g.MeasureString(dp, small, 100, sf).Width + 2 : 0;
        float wi = g.MeasureString(ip, big, 200, sf).Width;
        g.DrawString(ip, big, b, r.Right - wd - wi, bl - Asc(big), sf);
        // 小数位：下标，基线比大字低一点
        if (dp.Length > 0) g.DrawString(dp, small, b, r.Right - wd + 1, bl + 2 - Asc(small), sf);
    }

    /// <summary>时刻：HH:MM 正常字号，十分之一分钟（6 秒一档）用小字上标。</summary>
    static void DrawTime(Graphics g, string t, Font big, Font small, Brush b, RectangleF r, float bl)
    {
        if (t.Length == 0) return;
        int dot = t.IndexOf('.');
        string main = dot < 0 ? t : t[..dot], frac = dot < 0 ? "" : t[(dot + 1)..];
        var sf = StringFormat.GenericTypographic;
        float wf = g.MeasureString("0", small, 100, sf).Width + 2;
        float wm = g.MeasureString(main, big, 200, sf).Width;
        g.DrawString(main, big, b, r.Right - wf - wm, bl - Asc(big), sf);
        // 十分之一分钟：上标，小字顶端和大字顶端齐
        if (frac.Length > 0) g.DrawString(frac, small, b, r.Right - wf + 1, bl - big.Size * 0.72f + small.Size * 0.72f - Asc(small) , sf);
    }

    void DrawSign(Graphics g, string sign, RectangleF r, Color fg)
    {
        using var pen = new Pen(fg, 2);
        using var b = new SolidBrush(fg);
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, h = Math.Min(r.Height, r.Width * 0.9f);
        switch (sign)
        {
            case "yen":
                {
                    // 原版：120×60 画框里 Arial 粗体 80 号「¥」，居中
                    float k = Math.Min(r.Width / 120f, r.Height / 60f);
                    using var yf = new Font(FontInstalled("Arial") ? "Arial" : "Segoe UI", 80 * k, FontStyle.Bold, GraphicsUnit.Pixel);
                    // 按字身（大写高度）居中，不按行高
                    float capH = yf.Size * 0.716f;
                    var yr = new RectangleF(r.X, cy + capH / 2 - Asc(yf), r.Width, yf.GetHeight(g) + 2);
                    using var sf = (StringFormat)SfC.Clone(); sf.LineAlignment = StringAlignment.Near;
                    g.DrawString("¥", yf, b, yr, sf);
                    break;
                }
            case "short_distance":
            case "short":
                g.DrawPolygon(pen, [new PointF(cx - h / 2.4f, cy - h / 3), new PointF(cx + h / 2.4f, cy - h / 3), new PointF(cx, cy + h / 3)]); break;
            case "lzb":
            case "lzb_end":
            case "gnt":
            case "gnt_end":
                {
                    // 照原版 SVG：120×80 画框，框 92×72（左上 14,4），线宽 4；字 Arial 窄体 50 号居中；结束标志加一道红色对角线
                    string t = sign.StartsWith("lzb") ? "LZB" : "GNT";
                    float k = Math.Min(r.Width / 120f, r.Height / 80f);
                    float ox = cx - 60 * k, oy = cy - 40 * k;
                    var br = new RectangleF(ox + 14 * k, oy + 4 * k, 92 * k, 72 * k);
                    using var bp = new Pen(fg, Math.Max(1.5f, 4 * k));
                    // 字按原版 50 号；用排版测量（不带 GDI+ 默认留白），真放不下才横向压窄，不缩字高
                    using var tf = new Font(FontInstalled("Arial Narrow") ? "Arial Narrow" : "Arial", 50 * k, FontStyle.Regular, GraphicsUnit.Pixel);
                    var typo = StringFormat.GenericTypographic;
                    float tw = g.MeasureString(t, tf, 1000, typo).Width, room = br.Width - bp.Width * 2 - 2;
                    float sx = tw > room ? room / tw : 1;
                    float capH = tf.Size * 0.716f;
                    var st = g.Save();
                    g.TranslateTransform(cx - tw * sx / 2, cy + capH / 2 - Asc(tf));
                    g.ScaleTransform(sx, 1);
                    g.DrawString(t, tf, b, 0, 0, typo);
                    g.Restore(st);
                    if (sign.EndsWith("_end"))
                        using (var rp = new Pen(C("#e00000"), Math.Max(1.5f, 4 * k))) g.DrawLine(rp, br.Left, br.Bottom, br.Right, br.Top);
                    g.DrawRectangle(bp, br.X, br.Y, br.Width, br.Height);
                    break;
                }
            case "el1":
                {
                    float d = h / 2.2f;
                    var pts = new[] { new PointF(cx, cy - d), new PointF(cx + d, cy), new PointF(cx, cy + d), new PointF(cx - d, cy) };
                    using (var blue = new SolidBrush(C("#2445ff"))) g.FillPolygon(blue, pts);
                    g.DrawPolygon(pen, pts);
                    g.FillRectangle(Brushes.White, cx - d * 0.5f, cy + d * 0.1f, d, d * 0.22f);
                    g.FillRectangle(Brushes.White, cx - d * 0.5f, cy - d * 0.35f, d * 0.22f, d * 0.45f);
                    g.FillRectangle(Brushes.White, cx + d * 0.28f, cy - d * 0.35f, d * 0.22f, d * 0.45f);
                    break;
                }
            case "track_end":
            case "tracke_end":
                using (var p3 = new Pen(fg, 3))
                {
                    g.DrawLine(p3, r.X + 3, cy - h / 3, r.X + 3, cy + h / 3);
                    g.DrawLine(p3, r.X + 3, cy, r.Right - 2, cy);
                }
                break;
        }
    }

    void DrawIdle(Graphics g, RectangleF area)
    {
        using var fgB = new SolidBrush(ScreenFg);
        var f = F(17, FontStyle.Regular, CjkFont);
        var lines = IdleLines();
        float y = area.Y + 20;
        foreach (var l in lines)
        {
            DS(g, l, f, fgB, new RectangleF(area.X + 24, y, area.Width - 48, 26), SfL);
            y += 28;
        }
    }

    // ================= 弹出页 =================
    void DrawPopup(Graphics g, RectangleF area)
    {
        using var fgB = new SolidBrush(ScreenFg);
        using var pen2 = new Pen(ScreenFg, 2);
        var title = PopupTitle();
        var tr = new RectangleF(area.X, area.Y, area.Width, 30);
        using (var tb = new SolidBrush(Dark ? C("#2a2a2a") : C("#c8cad3"))) g.FillRectangle(tb, tr);
        g.DrawLine(pen2, tr.Left, tr.Bottom, tr.Right, tr.Bottom);
        DS(g, title, Fx(F(18, FontStyle.Bold), title), fgB, Inset(tr, 8, 0), SfL);
        var body = new RectangleF(area.X, tr.Bottom, area.Width, area.Height - tr.Height);
        switch (_pop)
        {
            case Pop.Dlc:
            case Pop.Tt:
            case Pop.Svc:
                DrawList(g, body); break;
            case Pop.Fsd: DrawFsd(g, body); break;
            case Pop.Zeit: DrawZeit(g, body); break;
        }
    }

    List<(string Id, string Text, string Sub)> CurrentList() => _pop switch
    {
        Pop.Dlc => _e.Store.Routes.Select(r => (r.Code, $"{r.Code}  {r.FullName}", T($"{r.ServiceCount} Züge{(r.AnchorCount == 0 ? "  · keine GPS-Punkte" : "")}", $"{r.ServiceCount} 车次{(r.AnchorCount == 0 ? " · 无 GPS 锚点" : "")}"))).ToList(),
        Pop.Tt => _e.Store.Route(_dlc!)?.Timetables.Select(t => (t.Index.ToString(), t.Name, T($"{t.Services.Count} Züge", $"{t.Services.Count} 车次"))).ToList() ?? [],
        // 照原版只在车次号和车次名称里找（不含发车时刻，免得输「15」把 15:xx 发车的都筛出来）；车次号以输入开头的排最前
        Pop.Svc => _svcList.Where(x => _search.Length == 0 || x.Text.Contains(_search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => _search.Length > 0 && SvcNumberStarts(x.Text, _search) ? 0 : 1).ToList(),
        _ => []
    };

    const int ListRows = 13;

    void DrawList(Graphics g, RectangleF body)
    {
        using var fgB = new SolidBrush(ScreenFg);
        using var selB = new SolidBrush(ScreenFg);
        using var selFg = new SolidBrush(ScreenBg);
        var list = CurrentList();
        NormalizeList(list.Count);
        float rh = body.Height / ListRows;
        for (int k = 0; k < ListRows && _scroll + k < list.Count; k++)
        {
            int i = _scroll + k;
            var r = new RectangleF(body.X + 2, body.Y + k * rh, body.Width - 4, rh);
            bool sel = i == _sel;
            if (sel) g.FillRectangle(selB, r);
            var b = sel ? selFg : fgB;
            DS(g, list[i].Text, F(17, FontStyle.Bold), b, new RectangleF(r.X + 8, r.Y, r.Width * 0.72f, rh), SfL);
            DS(g, list[i].Sub, Fx(F(15), list[i].Sub), b, new RectangleF(r.X + r.Width * 0.72f, r.Y, r.Width * 0.28f - 8, rh), SfR);
            int ii = i;
            _hits.Add((new RectangleF(FL + r.X, FT + r.Y, r.Width, r.Height), () => { _sel = ii; Confirm(); }));
        }
        if (list.Count == 0)
            DS(g, "（没有结果）", F(17, FontStyle.Regular), fgB, new RectangleF(body.X + 12, body.Y + 8, 400, 30), SfL);
        // 滚动位置
        if (list.Count > ListRows)
        {
            float h = body.Height * ListRows / list.Count;
            float y = body.Y + body.Height * _scroll / list.Count;
            g.FillRectangle(fgB, body.Right - 6, y, 4, h);
        }
    }

    void DrawFsd(Graphics g, RectangleF body)
    {
        using var fgB = new SolidBrush(ScreenFg);
        using var pen2 = new Pen(ScreenFg, 2);
        var fp = _e.Fp;
        if (fp == null) return;
        var left = new RectangleF(body.X, body.Y, body.Width * .45f, body.Height);
        g.DrawLine(pen2, left.Right, body.Y, left.Right, body.Bottom);
        var stops = fp.Book.Stops;
        var lines = FsdFields(fp);
        float y = body.Y + 6, rh = 27;
        foreach (var (k, val) in lines)
        {
            DS(g, k, Fx(F(16), k), fgB, new RectangleF(left.X + 10, y, 110, rh), SfL);
            DS(g, val, Fx(F(16, FontStyle.Bold), val), fgB, new RectangleF(left.X + 120, y, left.Width - 126, rh), SfL);
            y += rh;
        }
        // 停站表（从下往上读）
        var right = new RectangleF(left.Right + 4, body.Y, body.Width - left.Width - 6, body.Height);
        int fit = (int)(right.Height / 25);
        int n = stops.Count > fit ? fit - 1 : stops.Count;   // 放不下时顶上留一行写「还有几站」
        float rr = right.Height / Math.Max(n, 1);
        for (int k = 0; k < n; k++)
        {
            var st = stops[k];
            float yy = right.Bottom - (k + 1) * rr;
            bool pass = Live.Simulator.IsPass(st);
            DS(g, st.Def.Station, F(15, pass ? FontStyle.Regular : FontStyle.Bold), fgB, new RectangleF(right.X + 4, yy, right.Width * .55f, rr), SfL);
            DS(g, pass ? "" : UeTime.Hhmm(st.Def.Arr), F(15), fgB, new RectangleF(right.X + right.Width * .55f, yy, right.Width * .2f, rr), SfR);
            DS(g, UeTime.Hhmm(st.Def.Dep), F(15, FontStyle.Bold), fgB, new RectangleF(right.X + right.Width * .75f, yy, right.Width * .23f, rr), SfR);
        }
        if (stops.Count > n)
            DS(g, $"… +{stops.Count - n}", F(14), fgB, new RectangleF(right.X + 4, right.Y + 2, 200, 20), SfL);
    }

    void DrawZeit(Graphics g, RectangleF body)
    {
        using var fgB = new SolidBrush(ScreenFg);
        var f = F(17, FontStyle.Regular, CjkFont);
        var digits = UeTime.Hhmm(_zeitTemp, true);
        var df = F(64, FontStyle.Bold);
        var dr = new RectangleF(body.X, body.Y + 20, body.Width, 90);
        // 点空白处取消选中；点时/分/秒选中（灰框），滚轮或 ▲▼ 加减（等宽字体，按字符宽度切三段）
        _hits.Add((new RectangleF(FL + body.X, FT + body.Y, body.Width, body.Height), () => _zeitField = -1));
        float cw = g.MeasureString(digits, df, PointF.Empty, StringFormat.GenericTypographic).Width / digits.Length;
        float x0 = dr.X + (dr.Width - cw * digits.Length) / 2;
        for (int i = 0; i < 3; i++)
        {
            var fr = new RectangleF(x0 + i * 3 * cw - 6, dr.Y + 6, cw * 2 + 12, dr.Height - 8);
            if (_zeitField == i)
                using (var sel = new SolidBrush(Color.FromArgb(90, 128, 128, 128))) g.FillRectangle(sel, fr);
            int fi = i;
            _hits.Add((new RectangleF(FL + fr.X, FT + fr.Y, fr.Width, fr.Height), () => _zeitField = fi));
        }
        g.DrawString(digits, df, fgB, dr, SfC);
        DS(g, TimeModeText(), f, fgB, new RectangleF(body.X + 30, body.Y + 130, body.Width - 60, 30), SfL);
        float y = body.Y + 175;
        foreach (var h in TimeHelp()) { DS(g, h, f, fgB, new RectangleF(body.X + 30, y, body.Width - 60, 28), SfL); y += 30; }
    }

    // ================= 软键与按键 =================
    // 第 6 个（原版空着）：重新校准，快捷键 F5
    string[] TopLabels() => [T("Top", "置顶"), "S", "-5s", "+5s", Zh ? "DE" : "中", T("Kal", "校准"), "✸", "◑", T("UD", "全屏")];

    void TopKey(int key)
    {
        switch (key)
        {
            case 0: TopMostRequested?.Invoke(); break;
            case 1: _e.DoClock(c => c.TogglePause()); break;
            case 2: _e.DoClock(c => c.Adjust(-5)); break;
            case 3: _e.DoClock(c => c.Adjust(5)); break;
            case 4: _s.Lang = Zh ? "de" : "zh"; _s.Save(); break;
            case 5: Recalibrate(); break;
            case 6: _s.Night = !_s.Night; _s.Save(); break;
            case 7: _s.Dark = !_s.Dark; _s.Save(); break;
            case 8: FullscreenRequested?.Invoke(); break;
        }
        RefreshDisplay();
    }

    /// <summary>重新校准（顶排「校准」、F5、全局 Ctrl+Alt+F5）：关掉弹窗回到时刻表，提示马上挂出来。</summary>
    public void Recalibrate()
    {
        _pop = Pop.None;
        _e.Recalibrate();
        lock (_e.Sync) { _lastRecalSeq = _e.RecalSeq; _toast = _e.RecalNote; _toastAt = DateTime.UtcNow; }
        RefreshDisplay();
    }

    /// <summary>车次号（列表文字第一个词，去掉 ICE-/RE 这类字母前缀）是否以 s 开头。</summary>
    static bool SvcNumberStarts(string text, string s)
    {
        var first = text.Split(' ', 2)[0];
        var digits = new string(first.SkipWhile(c => !char.IsDigit(c)).ToArray());
        return first.StartsWith(s, StringComparison.OrdinalIgnoreCase) || digits.StartsWith(s, StringComparison.Ordinal);
    }

    /// <summary>软键的功能 id（德文原名）；显示文字见 SoftLabels。</summary>
    string[] SoftIds()
    {
        if (_pop == Pop.Zeit) return ["", "", "", "Std+", "Std−", "Min+", "Min−", _zeitMode == NavMode.Time ? "manuell" : "Zeit", "Ortung", ""];
        // 选车次时照原版：底下 10 个键变成数字键，按车次号筛选（◀ 删一位，▲▼ 选，E 确定，C 返回）
        // 选线路页按数字 = 直接在全部线路里搜车次号
        if (_pop is Pop.Svc or Pop.Dlc) return ["1", "2", "3", "4", "5", "6", "7", "8", "9", "0"];
        if (_pop == Pop.Tt) return ["", "", "", "", "", "", "", "", "", ""];
        var fp = _e.Fp;
        return ["Zug", fp != null ? "FSD" : "", "", "", "", fp != null ? "GW" : "", "Zeit", "", fp?.GntAvailable == true ? "GNT" : "", "Einst"];
    }

    string[] SoftLabels() => SoftIds().Select(id => !Zh ? id : id switch
    {
        "Zeit" when _pop == Pop.Zeit => "按时刻",
        "Zug" => "车次", "FSD" => "列车数据", "GW" => "正/反向", "Zeit" => "时钟", "GNT" => "摆式车", "Einst" => "设置",
        "Std+" => "时 +", "Std−" => "时 −", "Min+" => "分 +", "Min−" => "分 −", "manuell" => "手动", "Ortung" => "定位",
        _ => id
    }).ToArray();

    void Softkey(int i)
    {
        var lab = SoftIds()[i];
        if (lab.Length == 0) return;
        if (_pop == Pop.Dlc) OpenGlobalSvc();
        if (_pop == Pop.Svc) { AppendSearch(lab); return; }
        if (_pop == Pop.Zeit)
        {
            switch (i)
            {
                case 3: _zeitTemp = (_zeitTemp + 3600) % 86400; break;
                case 4: _zeitTemp = (_zeitTemp - 3600 + 86400) % 86400; break;
                case 5: _zeitTemp = (_zeitTemp + 60) % 86400; break;
                case 6: _zeitTemp = (_zeitTemp - 60 + 86400) % 86400; break;
                case 7: _zeitMode = _zeitMode == NavMode.Time ? NavMode.Manual : NavMode.Time; break;
                case 8: _zeitMode = NavMode.Gps; break;
            }
            Invalidate();
            return;
        }
        switch (lab)
        {
            case "Zug": OpenDlc(); break;
            case "FSD": _pop = _pop == Pop.Fsd ? Pop.None : Pop.Fsd; break;
            case "GW": _e.ToggleGleis(); break;
            case "Zeit":
                _zeitTemp = Math.Floor(_e.Clock.Now / 60) * 60;
                _zeitMode = _e.Nav.Mode == NavMode.TimePaused ? NavMode.Time : _e.Nav.Mode;
                _zeitField = -1;
                _pop = Pop.Zeit; break;
            case "GNT": _e.ToggleGnt(); break;
            case "Einst": SettingsRequested?.Invoke(); break;
        }
        Invalidate();
    }

    void OpenDlc()
    {
        _pop = Pop.Dlc; _search = "";
        var code = _e.Fp?.Book.Route.Code;
        _sel = code != null ? Math.Max(0, _e.Store.Routes.FindIndex(r => r.Code == code)) : 0;
        _scroll = Math.Max(0, _sel - 5);
    }

    void OpenSvc()
    {
        var r = _e.Store.Route(_dlc!);
        if (r == null) return;
        var tt = r.Timetables[_tt];
        _svcList = tt.Services.Where(s => s.Route.Count > 0)
            .OrderBy(s => s.StartTime ?? 0)
            .Select(s => (Book.MakeId(r.Code, _tt, s.Idx),
                $"{(string.IsNullOrEmpty(s.Service) ? s.Number : s.Service)}  {s.Name}",
                $"{UeTime.Hhmm(s.StartTime)}  {s.Info.Vehicle}"))
            .ToList();
        _pop = Pop.Svc; _sel = 0; _scroll = 0; _search = ""; _svcGlobal = false;
    }

    /// <summary>全部线路、全部时刻表的车次放进一张表，给选线路页直接按车次号搜。</summary>
    void OpenGlobalSvc()
    {
        _svcList = _e.Store.Routes
            .SelectMany(r => r.Timetables.SelectMany((tt, ti) => tt.Services.Where(s => s.Route.Count > 0).Select(s => (r, tt, ti, s))))
            .OrderBy(x => x.s.StartTime ?? 0)
            .Select(x => (Book.MakeId(x.r.Code, x.ti, x.s.Idx),
                $"{(string.IsNullOrEmpty(x.s.Service) ? x.s.Number : x.s.Service)}  {x.s.Name}",
                $"{x.r.Code}{(x.r.Timetables.Count > 1 ? "·" + (x.ti + 1) : "")}  {UeTime.Hhmm(x.s.StartTime)}  {x.s.Info.Vehicle}"))
            .ToList();
        _pop = Pop.Svc; _sel = 0; _scroll = 0; _search = ""; _svcGlobal = true;
    }

    /// <summary>选车次时删一位；全局搜索删空了就回到选线路。</summary>
    void BackspaceSearch()
    {
        var chars = StringInfo.ParseCombiningCharacters(_search);
        _search = _search[..chars[^1]];
        _sel = 0; _scroll = 0;
        if (_svcGlobal && _search.Length == 0) OpenDlc();
    }

    void Confirm()
    {
        switch (_pop)
        {
            case Pop.Dlc:
                {
                    var list = CurrentList();
                    if (list.Count == 0) return;
                    NormalizeList(list.Count);
                    _dlc = list[_sel].Id;
                    var r = _e.Store.Route(_dlc);
                    if (r == null) return;
                    if (r.Timetables.Count > 1) { _pop = Pop.Tt; _sel = 0; _scroll = 0; }
                    else { _tt = 0; OpenSvc(); }
                    break;
                }
            case Pop.Tt:
                NormalizeList(CurrentList().Count);
                _tt = _sel; OpenSvc(); break;
            case Pop.Svc:
                {
                    var list = CurrentList();
                    if (list.Count == 0) return;
                    NormalizeList(list.Count);
                    _e.LoadService(list[_sel].Id);
                    // 记住是从哪张车次表选进来的：时刻表页按 C 原样回到这里（含搜索词和选中行）
                    _svcBack = (_svcList, _svcGlobal, _search, _sel, _scroll, _dlc, _tt);
                    _pop = Pop.None;
                    break;
                }
            case Pop.Fsd: _pop = Pop.None; break;
            case Pop.Zeit:
                {
                    var t = _zeitTemp; var m = _zeitMode;
                    _e.DoClock(c => { if (m != NavMode.Gps) c.Set(t); });
                    _e.SetMode(m);
                    _pop = Pop.None;
                    break;
                }
        }
        Invalidate();
    }

    void Cancel()
    {
        if (_pop == Pop.Svc && _svcGlobal) OpenDlc();
        else if (_pop == Pop.Svc && _search.Length > 0) { _search = ""; _sel = 0; }
        else if (_pop == Pop.Svc) { _pop = _e.Store.Route(_dlc!)?.Timetables.Count > 1 ? Pop.Tt : Pop.Dlc; _sel = 0; _scroll = 0; }
        else if (_pop == Pop.Tt) OpenDlc();
        else if (_pop == Pop.None)
        {
            // 时刻表页按 C：回到选车次的列表（上次从哪张表、搜了什么就回哪）；没有记录（自动匹配进来的）就回选线路
            if (_svcBack is { } b)
            {
                (_svcList, _svcGlobal, _search, _sel, _scroll, _dlc, _tt) = b;
                _pop = Pop.Svc;
            }
            else OpenDlc();
        }
        else _pop = Pop.None;
        Invalidate();
    }

    /// <summary>右列：0 C, 1 ◀, 2 ▶, 3 ▲, 4 ▼, 5 E</summary>
    void RightKey(int k)
    {
        bool list = _pop is Pop.Dlc or Pop.Tt or Pop.Svc;
        switch (k)
        {
            case 0: Cancel(); return;
            case 5:
                if (_pop != Pop.None) Confirm();
                else _e.Do(n => n.ToggleTimePause());
                break;
            case 3 or 4 when _pop == Pop.Zeit:
                if (_zeitField >= 0) AdjustZeit(k == 3 ? 1 : -1);
                break;
            case 3: if (list) _sel--; else if (_pop == Pop.None) _e.Do(n => n.MoveMarker(+1)); break;
            case 4: if (list) _sel++; else if (_pop == Pop.None) _e.Do(n => n.MoveMarker(-1)); break;
            case 1:
                // 选车次且已经输了号码：◀ 删一位（原版的「<」）；否则翻页
                if (_pop == Pop.Svc && _search.Length > 0) BackspaceSearch();
                else if (list) _sel -= ListRows; else if (_pop == Pop.None) _e.Do(n => n.Page(-1));
                break;
            case 2: if (list) _sel += ListRows; else if (_pop == Pop.None) _e.Do(n => n.Page(+1)); break;
        }
        Invalidate();
    }

    // ---- 鼠标 ----
    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        float lx = (e.X - _ox) / _scale, ly = (e.Y - _oy) / _scale;
        for (int i = _hits.Count - 1; i >= 0; i--)
            if (_hits[i].R.Contains(lx, ly))
            {
                var act = _hits[i].A;
                act();
                Invalidate();
                if (_repeatable.Contains(act)) StartRepeat(act);
                return;
            }
    }

    // ---- 方向键按住连续动：0.35 s 后开始，越按越快 ----
    readonly HashSet<Action> _repeatable = [];
    System.Windows.Forms.Timer? _repeatTimer;
    int _repeatCount;

    void StartRepeat(Action act)
    {
        StopRepeat();
        _repeatCount = 0;
        _repeatTimer = new System.Windows.Forms.Timer { Interval = 350 };
        _repeatTimer.Tick += (_, _) =>
        {
            if ((MouseButtons & MouseButtons.Left) == 0) { StopRepeat(); return; }
            act();
            RefreshDisplay();
            _repeatCount++;
            if (_repeatTimer != null) _repeatTimer.Interval = _repeatCount < 8 ? 90 : _repeatCount < 30 ? 50 : 30;
        };
        _repeatTimer.Start();
    }

    void StopRepeat()
    {
        _repeatTimer?.Dispose();
        _repeatTimer = null;
    }

    protected override void OnMouseUp(MouseEventArgs e) { StopRepeat(); base.OnMouseUp(e); }
    protected override void OnMouseCaptureChanged(EventArgs e) { StopRepeat(); base.OnMouseCaptureChanged(e); }

    protected override void OnMouseWheel(MouseEventArgs e)
        => Scroll(Math.Sign(e.Delta));

    /// <summary>滚轮一格 = 按一次 ▲（往上滚）或 ▼（往下滚），跟实体键一样。</summary>
    void Scroll(int direction)
    {
        if (direction > 0) RightKey(3);
        else if (direction < 0) RightKey(4);
        RefreshDisplay();
    }

    // ---- 键盘（原版没有键盘，这里按帮助页的编号补上） ----
    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.Enter or Keys.Escape or Keys.Back || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        e.Handled = HandleKey(e.KeyCode);
        e.SuppressKeyPress = e.Handled;
    }

    bool HandleKey(Keys key)
    {
        bool list = _pop is Pop.Dlc or Pop.Tt or Pop.Svc;
        switch (key)
        {
            case Keys.Up: RightKey(3); break;
            case Keys.Down: RightKey(4); break;
            case Keys.Left: RightKey(1); break;
            case Keys.Right: RightKey(2); break;
            case Keys.PageUp: RightKey(2); break;
            case Keys.PageDown: RightKey(1); break;
            case Keys.Enter: RightKey(5); break;
            case Keys.Escape: RightKey(0); break;
            case Keys.Back:
                if (_pop == Pop.Svc && _search.Length > 0) BackspaceSearch();
                else RightKey(0);
                break;
            case Keys.F11: FullscreenRequested?.Invoke(); break;
            case Keys.F5: Recalibrate(); break;
            default:
                if (!list || _pop != Pop.Svc)
                {
                    int d = key switch { >= Keys.D0 and <= Keys.D9 => key - Keys.D0, >= Keys.NumPad0 and <= Keys.NumPad9 => key - Keys.NumPad0, _ => -1 };
                    if (d >= 0) { Softkey(d == 0 ? 9 : d - 1); return true; }
                    if (key == Keys.S && !list) { TopKey(1); return true; }
                    if (key == Keys.E) { RightKey(5); return true; }
                    if (key == Keys.C) { RightKey(0); return true; }
                }
                return false;
        }
        RefreshDisplay();
        return true;
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        // 远程输入/输入法送来的字符（没有对应的按键码）：数字照样当软键用
        if (_pop != Pop.Svc && e.KeyChar is >= '0' and <= '9')
        {
            int d = e.KeyChar - '0';
            Softkey(d == 0 ? 9 : d - 1); e.Handled = true; return;
        }
        if (_pop == Pop.Svc && !char.IsControl(e.KeyChar))
        {
            AppendSearch(e.KeyChar.ToString()); e.Handled = true;
        }
    }

    void AppendSearch(string text)
    {
        _search += text;
        _sel = 0;
        _scroll = 0;
        RefreshDisplay();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            StopRepeat();
            RemoveWebView();
            foreach (var f in _fonts.Values) f.Dispose();
        }
        base.Dispose(disposing);
    }
}
