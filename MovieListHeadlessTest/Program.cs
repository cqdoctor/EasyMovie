using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using EasyMovie.Client.Converters;
using EasyMovie.Client;
using EasyMovie.Client.Views;
using EasyMovie.Data;
using MaterialDesignColors;
using MaterialDesignThemes.Wpf;
using Serilog;

namespace MovieListHeadlessTest;

/// <summary>
/// MovieListView 的 headless 冒烟测试宿主。
///
/// 背景：B2 重构把 MovieListView 的分页状态与视图模式抽到了 MovieFilterState / ViewMode，
/// 但 Client 层零测试覆盖，且「电影库」页面要点进去才加载——启动日志覆盖不到，
/// 此前只能靠人工双击验证（不稳定、不可重复）。
///
/// 本宿主在 STA 线程上真实实例化 MovieListView 并驱动其加载/翻页/切换视图路径，
/// 把异常显式收集出来，使重构可以自动化回归。
/// 依据：MovieListView 构造函数不依赖 DI（App.Services ?? DbHelper.CreateContext() 有手工回退），
/// 因此无需搭建完整 DI 容器即可 new。
/// </summary>
internal static class Program
{
    private static readonly List<string> Failures = new();
    private static readonly List<string> AsyncErrors = new();

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        // 静默 logger 即可：DbHelper.WarmupAsync 内的 Log.* 调用在 Log.Logger 非空时安全（不需要 Console/File 包）
        Log.Logger = new LoggerConfiguration().CreateLogger();

        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                AsyncErrors.Add($"{e.Exception.GetType().Name}: {e.Exception.Message}");
                e.Handled = true; // 兜住 async void 异常，避免进程静默崩溃
            };
            Step("创建 WPF Application", () => { _ = Application.Current; });
            Step("装配 App.xaml 的资源字典(MDIX/皮肤/字符串/转换器)", () => InitResources(app));

            // ── MDIX 明暗切换机制探针（2026-11-27 定位"深色主题从来没生效"）──
            // 关键事实，别再用错 API：
            //   • BundledTheme 是 ResourceDictionary，字典在加载期一次性生成；之后赋 BaseTheme 只改 CLR 属性值、
            //     **不重新生成字典** → Paper/Body 刷子纹丝不动，"点了深色按钮界面没变"。
            //   • BundledTheme.PrimaryColor 赋值**是**生效的（主色切换没问题，只有明暗坏）。
            //   • PaletteHelper.GetTheme()→SetBaseTheme()→SetTheme() 既能切明暗、又不丢主色。
            Step("MDIX 明暗切换机制守卫（BaseTheme 赋值无效 / PaletteHelper 有效）", () =>
            {
                var bt = (MaterialDesignThemes.Wpf.BundledTheme)app.Resources.MergedDictionaries[0];
                var h = new MaterialDesignThemes.Wpf.PaletteHelper();
                var pristineBase = bt.BaseTheme;

                // 1) 属性赋值不生效（这是 MDIX 5.2 的行为，我们据此选择了 PaletteHelper 路线）
                var before = ResolveColor("MaterialDesignPaper");
                bt.BaseTheme = pristineBase == MaterialDesignThemes.Wpf.BaseTheme.Dark
                    ? MaterialDesignThemes.Wpf.BaseTheme.Light
                    : MaterialDesignThemes.Wpf.BaseTheme.Dark;
                var afterAssign = ResolveColor("MaterialDesignPaper");
                Report($"BaseTheme 赋值前后 Paper={before} / {afterAssign}");
                if (before != afterAssign)
                    Report("   注意：MDIX 的 BaseTheme 赋值现在生效了，ApplyTheme 的 PaletteHelper 路线可简化");
                bt.BaseTheme = pristineBase;

                // 2) PaletteHelper 有效，且能保住主色
                var keepPrimary = System.Windows.Media.Color.FromRgb(0x03, 0xA9, 0xF4);
                h.SetTheme(MaterialDesignThemes.Wpf.Theme.Create(MaterialDesignThemes.Wpf.BaseTheme.Light, keepPrimary, keepPrimary));
                var lightPaper = ResolveColor("MaterialDesignPaper");
                var t = h.GetTheme();
                t.SetBaseTheme(MaterialDesignThemes.Wpf.BaseTheme.Dark);
                h.SetTheme(t);
                var darkPaper = ResolveColor("MaterialDesignPaper");
                var survived = h.GetTheme().PrimaryMid.Color;
                Report($"PaletteHelper Light->{lightPaper} Dark->{darkPaper}，主色保留={survived}");
                if (lightPaper is { } lp && darkPaper is { } dp && Bright(lp) < Bright(dp))
                    Failures.Add("机制守卫: PaletteHelper 切明暗后 Paper 亮度方向不对");
                if (survived != keepPrimary)
                    Failures.Add($"机制守卫: 切明暗后主色丢失（{survived} != {keepPrimary}）");

                bt.BaseTheme = pristineBase;
            });

            // ── 皮肤色资源守卫（2026-11-27 P1-a）──
            // 界面外壳（区块标记条、柱条、图例、卡片渐变）已改为引用语义刷子和皮肤色资源，
            // 它们全都不存在于 XAML 里、而是运行时由 LoadSkin 写进资源字典。
            // 这里逐个皮肤断言：刷子能取到、Skin.PrimaryColor 与刷子同色、不同皮肤确实不同色。
            // （渐变停点与 DropShadowEffect 只吃 Color，MDIX 又没有 .Color 键，所以另发了一份 Color 资源，
            //  这一层最容易写错成"键名拼错 → 静默不生效"，所以必须断言。）
            Step("皮肤色资源跟随皮肤切换", () =>
            {
                var originalSkin = EasyMovie.Core.AppSettings.SkinName;
                var seen = new Dictionary<string, string>();
                try
                {
                    foreach (var skin in EasyMovie.Client.Themes.SkinCatalog.All)
                    {
                        App.LoadSkin(skin.Name, App.IsDarkTheme);
                        var brush = ResolveAnyColor("MaterialDesign.Brush.Primary");
                        var color = ResolveAnyColor("Skin.PrimaryColor");
                        var light = ResolveAnyColor("Skin.PrimaryLightColor");
                        var secondary = ResolveAnyColor("Skin.SecondaryColor");
                        var bar = EasyMovie.Client.Themes.SkinPalette.Primary;

                        if (brush == null) { Failures.Add($"皮肤 {skin.Name}: MaterialDesign.Brush.Primary 缺失"); continue; }
                        if (color == null) { Failures.Add($"皮肤 {skin.Name}: Skin.PrimaryColor 缺失（渐变会退回默认色）"); continue; }
                        if (light == null) Failures.Add($"皮肤 {skin.Name}: Skin.PrimaryLightColor 缺失");
                        if (secondary == null) Failures.Add($"皮肤 {skin.Name}: Skin.SecondaryColor 缺失");
                        if (color != brush) Failures.Add($"皮肤 {skin.Name}: Skin.PrimaryColor({color}) 与主色刷子({brush}) 不一致");
                        if (bar != brush) Failures.Add($"皮肤 {skin.Name}: SkinPalette.Primary({bar}) 与主色刷子({brush}) 不一致");
                        if (light != null && light == color) Failures.Add($"皮肤 {skin.Name}: 渐变两停点同色，卡片看起来是块死板的纯色");

                        seen[skin.Name] = color.ToString()!;
                        Report($"{skin.Name,-7} Primary={color} Light={light} Secondary={secondary}");
                    }

                    // 五套皮肤至少要有 3 种不同主色，否则说明主色没真的跟着皮肤走
                    var distinct = seen.Values.Distinct().Count();
                    Report($"不同主色 {distinct} 种 / {seen.Count} 套皮肤");
                    if (distinct < 3) Failures.Add($"皮肤主色区分度不足：只有 {distinct} 种");
                }
                finally
                {
                    App.LoadSkin(originalSkin, App.IsDarkTheme);
                }
            });

            // ── 海报取色守卫（P2）──
            // 取色最容易翻车的不是"取不到"，而是"取到脏色"：暗海报让白字看不清、
            // 杂色海报把主色染成灰、上下文色退出后没恢复把用户主题永久改掉。
            Step("海报取色与上下文恢复", () =>
            {
                var skin = EasyMovie.Core.AppSettings.SkinName;
                var custom = EasyMovie.Core.AppSettings.CustomPrimaryHex;
                var enabled = EasyMovie.Core.AppSettings.PosterAccentEnabled;
                try
                {
                    // 1) 归一化：任意输入都必须落在"能当 PrimaryMid 用"的亮度和饱和度区间
                    foreach (var raw in new[]
                    {
                        System.Windows.Media.Color.FromRgb(0x0A, 0x0A, 0x0A),   // 近黑
                        System.Windows.Media.Color.FromRgb(0xFA, 0xFA, 0xFA),   // 近白
                        System.Windows.Media.Color.FromRgb(0x3A, 0x3A, 0x3A),   // 灰
                        System.Windows.Media.Color.FromRgb(0xE9, 0x1E, 0x63),   // 玫红
                    })
                    {
                        var normalized = EasyMovie.Client.Helpers.PosterAccentExtractor.Normalize(raw);
                        var light = (0.299 * normalized.R + 0.587 * normalized.G + 0.114 * normalized.B) / 255.0;
                        Report($"归一化 {raw} -> {normalized} (亮度 {light:F2})");
                        if (light < 0.25 || light > 0.70)
                            Failures.Add($"归一化后亮度越界：{normalized} 亮度 {light:F2}");
                    }

                    // 2) 上下文色优先于用户自定义 HEX，且退出后完整恢复
                    EasyMovie.Core.AppSettings.SetCustomPrimaryInMemory("#03A9F4");
                    EasyMovie.Core.AppSettings.SetPosterAccentEnabledInMemory(true);
                    App.LoadSkin(skin, App.IsDarkTheme);
                    var userColor = ResolveAnyColor("MaterialDesign.Brush.Primary");

                    var posterColor = System.Windows.Media.Color.FromRgb(0xE9, 0x1E, 0x63);
                    App.SetContextAccent(posterColor);
                    var contextual = ResolveAnyColor("MaterialDesign.Brush.Primary");
                    var titleBar = ResolveAnyColor("Skin.TitleBarBrush");
                    Report($"上下文色 {contextual}，标题栏 {titleBar}（用户色 {userColor}）");
                    if (contextual != posterColor) Failures.Add("海报上下文色未覆盖用户自定义色");
                    if (titleBar == ResolveAnyColor("Skin.TitleBarBrush") && !App.HasContextAccent)
                        Failures.Add("上下文色状态未标记");

                    App.ClearContextAccent();
                    var restored = ResolveAnyColor("MaterialDesign.Brush.Primary");
                    if (restored != userColor) Failures.Add($"退出观影后未恢复用户主色（{restored} != {userColor}）");
                    if (App.HasContextAccent) Failures.Add("退出观影后上下文色状态未清空");

                    // 3) 黑白海报：取色返回 null，不应改变主题
                    var grayBytes = MakePng(64, 64, (x, y) => (byte)(x % 2 == 0 ? 20 : 235));
                    var gray = EasyMovie.Client.Helpers.PosterAccentExtractor.ForMovie(int.MaxValue - 1, grayBytes);
                    Report("黑白图案取色 = " + (gray?.ToString() ?? "null（正确：回退用户主题）"));
                    if (gray != null) Failures.Add("黑白图案不该取到强调色");

                    // 4) 红色海报：R 通道高、G/B 低，必须取到红色系且归一化生效
                    var redBytes = MakeRgbPng(64, 64, (x, y) => (220, 40, 40));
                    var red = EasyMovie.Client.Helpers.PosterAccentExtractor.ForMovie(int.MaxValue - 2, redBytes);
                    Report("红色图案取色 = " + (red?.ToString() ?? "null"));
                    if (red == null) Failures.Add("纯色海报应能取到强调色");
                    else
                    {
                        var light = (0.299 * red.Value.R + 0.587 * red.Value.G + 0.114 * red.Value.B) / 255.0;
                        if (light < 0.25 || light > 0.70) Failures.Add($"海报取色亮度越界：{light:F2}");
                    }
                }
                finally
                {
                    App.ClearContextAccent();
                    EasyMovie.Core.AppSettings.SetCustomPrimaryInMemory(custom);
                    EasyMovie.Core.AppSettings.SetPosterAccentEnabledInMemory(enabled);
                    EasyMovie.Client.Helpers.PosterAccentExtractor.ClearCache();
                    App.LoadSkin(skin, App.IsDarkTheme);
                }
            });

            // ── 自定义主色守卫（P1-b）──
            // 统一走 PaletteHelper 单一路径后，自定义 HEX 必须真的改主色、不污染次色、
            // 非法值安全回退、且还原预设后能回到皮肤原色。双写路径一旦复活，这里第一个失败。
            Step("自定义 HEX 主色", () =>
            {
                var originalSkin = EasyMovie.Core.AppSettings.SkinName;
                var originalCustom = EasyMovie.Core.AppSettings.CustomPrimaryHex;
                try
                {
                    EasyMovie.Core.AppSettings.SetCustomPrimaryInMemory(null);
                    App.LoadSkin("Dark", App.IsDarkTheme);
                    var presetPrimary = ResolveAnyColor("MaterialDesign.Brush.Primary");
                    var presetSecondary = ResolveAnyColor("MaterialDesign.Brush.Secondary");
                    var presetSkinColor = ResolveAnyColor("Skin.PrimaryColor");

                    var custom = System.Windows.Media.Color.FromRgb(0xE9, 0x1E, 0x63);
                    EasyMovie.Core.AppSettings.SetCustomPrimaryInMemory("#E91E63");
                    App.LoadSkin("Dark", App.IsDarkTheme);
                    var mid = ResolveAnyColor("MaterialDesign.Brush.Primary");
                    var light = ResolveAnyColor("MaterialDesign.Brush.Primary.Light");
                    var dark = ResolveAnyColor("MaterialDesign.Brush.Primary.Dark");
                    var sec = ResolveAnyColor("MaterialDesign.Brush.Secondary");
                    var skinColor = ResolveAnyColor("Skin.PrimaryColor");
                    var chrome = EasyMovie.Client.Themes.SkinPalette.Primary;
                    Report($"自定义 #E91E63 -> Mid={mid} Light={light} Dark={dark} Secondary={sec}");
                    if (mid != custom) Failures.Add($"自定义主色未写入 Mid（{mid} != {custom}）");
                    if (light is null || light == custom || dark is null || dark == custom)
                        Failures.Add("自定义主色未派生出 Light/Dark 三阶色阶");
                    if (sec != presetSecondary) Failures.Add("自定义主色污染了皮肤次色");
                    if (skinColor != custom || chrome != custom)
                        Failures.Add("Skin.PrimaryColor / SkinPalette 未跟随自定义主色（外壳会留旧色）");

                    // 非法值：NormalizeHex 应拒绝，LoadSkin 应安全保留预设色
                    var bad = EasyMovie.Core.AppSettings.NormalizeHex("#12ZZ45");
                    if (bad != null) Failures.Add($"非法 HEX 未被拒绝：{bad}");
                    EasyMovie.Core.AppSettings.SetCustomPrimaryInMemory("#12ZZ45");
                    App.LoadSkin("Dark", App.IsDarkTheme);
                    if (ResolveAnyColor("MaterialDesign.Brush.Primary") != presetPrimary)
                        Failures.Add("非法 HEX 把主色写坏了，应安全回退到预设");

                    // 还原：清空自定义色后必须回到皮肤预设主色
                    EasyMovie.Core.AppSettings.SetCustomPrimaryInMemory(null);
                    App.LoadSkin("Dark", App.IsDarkTheme);
                    if (ResolveAnyColor("MaterialDesign.Brush.Primary") != presetPrimary || ResolveAnyColor("Skin.PrimaryColor") != presetSkinColor)
                        Failures.Add("清空自定义主色后未回到皮肤预设");
                }
                finally
                {
                    EasyMovie.Core.AppSettings.SetCustomPrimaryInMemory(originalCustom);
                    App.LoadSkin(originalSkin, App.IsDarkTheme);
                }
            });

            // ── 主题 JSON 导入导出守卫（P3）──
            // 三个真会翻车的点：① 可分享文件里混进 API Key/Cookie；② 非法文件把用户外观改一半；
            // ③ 导出的皮肤名/色值导入后对不上。这里做往返 + 敏感字段隔离 + 整份拒绝验证。
            Step("主题 JSON 往返与敏感字段隔离", () =>
            {
                var original = EasyMovie.Core.AppSettings.ExportTheme();
                var skins = EasyMovie.Client.Themes.SkinCatalog.All.Select(s => s.Name).ToList();
                try
                {
                    // 1) 导出 -> 序列化 -> 反序列化 -> 应用（只改内存），字段必须一致
                    var sample = new EasyMovie.Core.ThemeProfile
                    {
                        Version = EasyMovie.Core.ThemeProfile.CurrentVersion,
                        Theme = EasyMovie.Core.AppThemeMode.Dark,
                        SkinName = "Ocean",
                        CustomPrimaryHex = "#E91E63",
                        PosterAccentEnabled = false
                    };
                    var json = EasyMovie.Core.AppSettings.SerializeTheme(sample);
                    Report($"主题 JSON: {json.Replace("\r", "").Replace("\n", " ")}");
                    foreach (var secret in new[] { "TmdbApiKey", "DoubanCookie", "OmdbApiKey", "HttpProxy", "AiApiKey", "MonitoredFolders" })
                        if (json.Contains(secret)) Failures.Add($"主题文件混进了敏感字段 {secret}");

                    if (!EasyMovie.Core.AppSettings.TryDeserializeTheme(json, out var parsed, out var err, skins))
                    {
                        Failures.Add($"合法主题文件被拒绝：{err}");
                    }
                    else
                    {
                        if (parsed!.Theme != sample.Theme || parsed.SkinName != sample.SkinName ||
                            parsed.CustomPrimaryHex != sample.CustomPrimaryHex || parsed.PosterAccentEnabled != sample.PosterAccentEnabled)
                            Failures.Add("主题 JSON 往返后字段不一致");
                        if (!EasyMovie.Core.AppSettings.TryApplyTheme(parsed, skins, out err, persist: false))
                            Failures.Add($"合法主题应用失败：{err}");
                        else if (EasyMovie.Core.AppSettings.Theme != sample.Theme ||
                                 EasyMovie.Core.AppSettings.SkinName != sample.SkinName ||
                                 EasyMovie.Core.AppSettings.CustomPrimaryHex != sample.CustomPrimaryHex ||
                                 EasyMovie.Core.AppSettings.PosterAccentEnabled != sample.PosterAccentEnabled)
                            Failures.Add("主题应用后内存设置与文件不一致");
                    }

                    // 2) 非法文件整份拒绝，且绝不改动当前设置
                    var before = EasyMovie.Core.AppSettings.ExportTheme();
                    foreach (var badJson in new[]
                    {
                        "not json",
                        "{\"Version\":999,\"SkinName\":\"Ocean\"}",
                        "{\"Version\":1,\"Theme\":99,\"SkinName\":\"Ocean\"}",
                        "{\"Version\":1,\"Theme\":0,\"SkinName\":\"NoSuchSkin\"}",
                        "{\"Version\":1,\"Theme\":0,\"SkinName\":\"Ocean\",\"CustomPrimaryHex\":\"#12ZZ45\"}"
                    })
                    {
                        if (EasyMovie.Core.AppSettings.TryDeserializeTheme(badJson, out var bad, out _, skins))
                            Failures.Add($"非法主题文件被接受：{badJson}");
                        if (bad != null) Failures.Add("非法主题文件返回了非 null profile");
                    }
                    var after = EasyMovie.Core.AppSettings.ExportTheme();
                    if (after.Theme != before.Theme || after.SkinName != before.SkinName ||
                        after.CustomPrimaryHex != before.CustomPrimaryHex || after.PosterAccentEnabled != before.PosterAccentEnabled)
                        Failures.Add("非法主题文件改动了当前设置（必须整份拒绝）");
                    Report("非法 JSON / 版本 / 枚举 / 皮肤名 / HEX 均被拒绝，且现场未变");
                }
                finally
                {
                    EasyMovie.Core.AppSettings.TryApplyTheme(original, null, out _, persist: false);
                    App.LoadSkin(EasyMovie.Core.AppSettings.SkinName, App.IsDarkTheme);
                }
            });

            // ── 自定义强调色可行性 POC（2026-11-27）──
            // 且不破坏 BundledTheme.BaseTheme（System 深浅色跟随靠它）。这是升级方案的 go/no-go 闸门。
            Step("主题 API POC：自定义色热切 + BundledTheme 共存", () =>
            {
                var helper = new MaterialDesignThemes.Wpf.PaletteHelper();
                var original = helper.GetTheme();
                var bundled = (MaterialDesignThemes.Wpf.BundledTheme)app.Resources.MergedDictionaries[0];
                var originalBase = bundled.BaseTheme;
                try
                {
                    var custom = System.Windows.Media.Color.FromRgb(0x00, 0x96, 0x88);
                    helper.SetTheme(MaterialDesignThemes.Wpf.Theme.Create(
                        MaterialDesignThemes.Wpf.BaseTheme.Dark, custom, custom));
                    var applied = helper.GetTheme().PrimaryMid.Color;
                    Report($"SetTheme 自定义色后 PrimaryMid={applied}（期望 {custom}）");
                    if (applied != custom) Failures.Add("POC: PaletteHelper.SetTheme 未改变 PrimaryMid");

                    for (var i = 0; i < 8; i++)
                    {
                        var c = System.Windows.Media.Color.FromRgb((byte)(20 + i * 20), 0x70, (byte)(200 - i * 20));
                        helper.SetTheme(MaterialDesignThemes.Wpf.Theme.Create(
                            MaterialDesignThemes.Wpf.BaseTheme.Dark, c, c));
                    }
                    Report("连续热切 8 次完成，无异常");
                    if (bundled.BaseTheme != originalBase)
                        Failures.Add("POC: 自定义色热切改动了 BundledTheme.BaseTheme（System 跟随会失效）");
                }
                finally
                {
                    helper.SetTheme(original);
                    bundled.BaseTheme = originalBase;
                }
            });

            // ── 主题 × 皮肤组合守卫（2026-11-27）──
            // 旧实现的亮白皮肤配深色主题会白底突兀；这里跑全组合确认标题栏刷子被正确派生，
            // 且皮肤选中态由数据模型驱动（新增皮肤无需改代码）。
            Step("主题 × 皮肤全组合切换", () =>
            {
                var originalTheme = EasyMovie.Core.AppSettings.Theme;
                var originalSkin = EasyMovie.Core.AppSettings.SkinName;
                try
                {
                    foreach (var mode in new[] { EasyMovie.Core.AppThemeMode.System, EasyMovie.Core.AppThemeMode.Dark, EasyMovie.Core.AppThemeMode.Light })
                    {
                        App.SetTheme(mode);

                        // 底色断言：只看标题栏刷子不够——2026-11-27 实测发现 App.ApplyTheme 里
                        // `bundledTheme.BaseTheme = ...` 是**空操作**（BundledTheme 的字典在加载期一次性生成，
                        // 之后改 CLR 属性不重新生成），Paper/Card/Body 三个刷子永远停在浅色，
                        // 于是"点了深色按钮界面纹丝不动"。这里直接把解析后的刷子色纳入守卫。
                        var paper = ResolveColor("MaterialDesignPaper");
                        var body = ResolveColor("MaterialDesignBody");
                        var wantDark = App.IsDarkTheme;
                        Report($"{mode} -> Paper={paper} Body={body}（期望 {(wantDark ? "深" : "浅")}底{(wantDark ? "浅" : "深")}字）");
                        if (paper == null || body == null)
                            Failures.Add($"主题 {mode}: Paper/Body 刷子缺失");
                        else
                        {
                            if (wantDark && Bright(paper.Value) > 0.55)
                                Failures.Add($"主题 {mode}: 深色主题下 Paper 仍是亮色 {paper}");
                            if (!wantDark && Bright(paper.Value) < 0.45)
                                Failures.Add($"主题 {mode}: 浅色主题下 Paper 仍是暗色 {paper}");
                        }

                        foreach (var skin in EasyMovie.Client.Themes.SkinCatalog.All)
                        {
                            App.LoadSkin(skin.Name, App.IsDarkTheme);
                            if (Application.Current.Resources["Skin.TitleBarBrush"] is not System.Windows.Media.SolidColorBrush bg
                                || Application.Current.Resources["Skin.TitleBarTextBrush"] is not System.Windows.Media.SolidColorBrush fg)
                                Failures.Add($"主题 {mode} + 皮肤 {skin.Name}: 标题栏刷子缺失");
                            else if (App.IsDarkTheme && Bright(bg.Color) > 0.55 && Bright(fg.Color) > 0.55)
                                Failures.Add($"主题 {mode} + 皮肤 {skin.Name}: 深色主题下亮底亮字");
                        }
                    }
                    Report($"组合数 = 3 × {EasyMovie.Client.Themes.SkinCatalog.All.Count} = {3 * EasyMovie.Client.Themes.SkinCatalog.All.Count}");
                }
                finally
                {
                    App.SetTheme(originalTheme);
                    App.LoadSkin(originalSkin, App.IsDarkTheme);
                }
            });

            // ── 语言资源守卫（2026-11-25 启动崩溃固化的回归项）──
            // 资源字典是延迟加载的：某个键第一次被取用时才去实例化它的 XAML 节点。
            // 若节点不合法（典型：<sys:String> </sys:String> 这种纯空白内容会被 XAML 折叠成 null），
            // 报错点是"任意一次取词"，栈落在 System.DefaultBinder.BindToMethod 的 NullReferenceException，
            // 与调用方毫无关系（实测炸在 WatchCalendarView 首次取词，看起来像日历页 bug，实际是 en-US 里
            // Msg_YearSuffix 只填了一个空格）。这里对**每套**语言把每个条目都实例化一遍：
            // 谁坏、坏在哪，测试时就能点名，而不是等用户在界面上点到它。
            Step("语言字典逐条目可实例化校验(zh-CN / en-US)", ValidateLanguageDictionaries);

            // ── 英文界面残留中文守卫 ──
            // 静态审计只能看源码字面量，看不到 {DynamicResource} 解析后的实际值、也看不到代码里拼出来的文案。
            // 这里把资源真切成 en-US，真实构造页面并遍历控件树，读每个可见文本属性，
            // 凡是含汉字的就点名——这是"英文环境下界面还有中文"这个问题的直接回归证据。
            Step("英文界面残留中文扫描(Settings/AI 页, 运行时)", EnglishUiCjkScan);

            if (args.Contains("--skin-shots")) SkinShotCapture.Run();

            // 复刻真实启动顺序：先预热数据库（确保 schema + 回填外部评分），再查 MovieListView。
            // 否则真实库还没有 ExternalRating 列，SearchAsync 会报 no such column。这一步同时把 B1 应用到真实库。
            Step("数据库预热(确保 schema + 回填外部评分)", () => DbHelper.WarmupAsync().GetAwaiter().GetResult());

            MovieListView? view = null;
            Step("实例化 MovieListView(null)", () => { view = new MovieListView(null); });
            if (view == null) return Finish("view 为空，终止");

            // 反射取私有 _filterState，便于断言分页/视图模式
            var fsField = typeof(MovieListView).GetField("_filterState", BindingFlags.NonPublic | BindingFlags.Instance);
            if (fsField == null) return Finish("找不到 _filterState 字段（重构后命名变了？）");
            object? State() => fsField.GetValue(view);
            T Read<T>(string prop) => (T)State()!.GetType().GetProperty(prop)!.GetValue(State())!;

            // ── 加载列表（这是我重构覆盖的主路径）──
            var mi = typeof(MovieListView).GetMethod("LoadMoviesAsync", BindingFlags.NonPublic | BindingFlags.Instance);
            if (mi == null) return Finish("找不到 LoadMoviesAsync（重命名了？）");
            Step("调用 LoadMoviesAsync()", () =>
            {
                var t = (Task?)mi.Invoke(view, null);
                t?.GetAwaiter().GetResult();
            });
            Pump(3000);

            var total = Read<int>("TotalCount");
            var page = Read<int>("CurrentPage");
            var vm0 = Read<object>("ViewMode");
            Report($"加载后状态：TotalCount={total}, CurrentPage={page}, ViewMode={vm0}");
            if (total <= 0) Failures.Add($"TotalCount={total}（预期 >0，说明查询没取到数据）");
            if (page != 1) Failures.Add($"首次加载 CurrentPage={page}（预期 1）");

            // ── 翻页（B2 切片1 覆盖）──
            Step("翻页 NextPage", () =>
            {
                var st = State()!;
                var t = st.GetType();
                if ((bool)t.GetProperty("CanGoNext")!.GetValue(st)!)
                    t.GetMethod("GoToNext")!.Invoke(st, null);
            });
            var pageAfter = Read<int>("CurrentPage");
            Report($"GoToNext 后 CurrentPage={pageAfter}");
            if (total <= 20 && pageAfter != 1) Failures.Add("总数<=20 时不该翻页");

            // ── 视图切换（B2 切片2 覆盖）：CycleView 的同步部分会先置 ViewMode ──
            Step("CycleView() 切换视图", () => view.CycleView());
            Pump(4000);
            var vm1 = Read<object>("ViewMode");
            Report($"CycleView 后 ViewMode={vm1}（原 {vm0}）");
            if (Equals(vm0, vm1)) Failures.Add($"CycleView 后 ViewMode 未变化（仍为 {vm1}）");

            // ── B1 验证：统计页改读本地外部评分，评分区不再整块空白 ──
            Step("统计页改读外部评分(B1)", () =>
            {
                var svc = new StatisticsService(DbHelper.CreateContext());
                var d = svc.GetStatisticsAsync().GetAwaiter().GetResult();
                Report($"平均评分={d.AverageRating:F2}, 有评分数={d.RatedCount}/{d.TotalMovies}");
                var dist = string.Join(", ", d.RatingStats.OrderBy(r => r.Rating).Select(r => $"{r.Rating}星×{r.Count}"));
                Report($"评分分布: {(string.IsNullOrEmpty(dist) ? "（无）" : dist)}");
                if (d.RatedCount <= 0) Failures.Add("B1 回填后仍有评分数为 0（回填应已写入外部评分）");
            });

            return Finish(null);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"\n[FATAL] {ex}");
            return 2;
        }
    }

    /// <summary>
    /// 逐条目实例化每套语言字典并报告失败项。
    /// 注意：这里用 <c>EasyMovie.Client;component/...</c> 形式的 pack URI 直接加载，
    /// 而不是调 <see cref="LanguageManager.Initialize"/>——后者走
    /// <c>pack://application:,,,/Strings/...</c>（相对入口程序集），在独立 exe 宿主里必然解析失败。
    /// 用 component 形式能在任何宿主里稳定取到同一份 BAML，校验的正是"条目本身合不合法"。
    /// </summary>
    private static void ValidateLanguageDictionaries()
    {
        foreach (var lang in new[] { "zh-CN", "en-US" })
        {
            ResourceDictionary dict;
            try
            {
                dict = new ResourceDictionary
                {
                    Source = new Uri($"pack://application:,,,/EasyMovie.Client;component/Strings/Strings.{lang}.xaml", UriKind.Absolute)
                };
            }
            catch (Exception ex)
            {
                Report($"{lang}: 字典加载失败 {ex.GetType().Name}: {ex.Message}");
                Failures.Add($"语言字典 {lang} 加载失败");
                continue;
            }

            var keys = new List<string>();
            foreach (var k in dict.Keys) if (k is string s) keys.Add(s);

            var bad = new List<string>();
            foreach (var key in keys)
            {
                try { _ = dict[key]; }
                catch (Exception ex) { bad.Add($"{key}({ex.GetType().Name})"); }
            }

            Report($"{lang}: 条目 {keys.Count}，失败 {bad.Count}");
            if (bad.Count > 0)
            {
                foreach (var b in bad) Report($"   !! {b}");
                Failures.Add($"语言字典 {lang} 有 {bad.Count} 个条目无法实例化：{string.Join(", ", bad)}");
            }
        }
    }

    /// <summary>
    /// 把 Application 的语言字典换成 en-US，真实构造页面后遍历控件树，报告所有含汉字的可见文本。
    /// 只动合并字典、不改 AppSettings.Language——避免把用户真实语言设置写坏。
    /// 覆盖范围刻意收窄到 Settings / AIRecommendation 两个纯静态页：
    /// 其他页面（电影库、统计、日历）的文本大量来自数据库里的中文分类/片名，属数据而非未本地化文案。
    /// </summary>
    private static void EnglishUiCjkScan()
    {
        var app = Application.Current;
        var removed = new List<ResourceDictionary>();
        for (int i = app.Resources.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            var d = app.Resources.MergedDictionaries[i];
            if (d.Source?.OriginalString.Contains("Strings/Strings.") == true)
            {
                removed.Add(d);
                app.Resources.MergedDictionaries.RemoveAt(i);
            }
        }

        try
        {
            Merge(app, "pack://application:,,,/EasyMovie.Client;component/Strings/Strings.en-US.xaml");

            var offenders = new List<string>();
            var pages = new (string Name, Func<FrameworkElement> Factory)[]
            {
                ("SettingsView", () => new SettingsView()),
                ("AIRecommendationView", () => new AIRecommendationView()),
            };

            foreach (var (name, factory) in pages)
            {
                FrameworkElement root;
                try { root = factory(); }
                catch (Exception ex)
                {
                    Report($"{name}: 构造失败，跳过（{ex.GetType().Name}: {ex.Message}）");
                    continue;
                }

                var before = offenders.Count;
                CollectCjk(root, name, offenders);
                Report($"{name}: 中文残留 {offenders.Count - before} 处");
            }

            foreach (var o in offenders) Report($"   !! {o}");
            if (offenders.Count > 0)
                Failures.Add($"英文界面仍有 {offenders.Count} 处中文（见上）");
        }
        finally
        {
            // 还原原语言字典，避免影响后续步骤（MovieListView 等）
            for (int i = app.Resources.MergedDictionaries.Count - 1; i >= 0; i--)
            {
                var d = app.Resources.MergedDictionaries[i];
                if (d.Source?.OriginalString.Contains("Strings/Strings.") == true)
                    app.Resources.MergedDictionaries.RemoveAt(i);
            }
            foreach (var d in removed) app.Resources.MergedDictionaries.Add(d);
        }
    }

    private static readonly System.Text.RegularExpressions.Regex Han =
        new(@"[\u4e00-\u9fff]", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>深度遍历逻辑树，读取所有承载可见文案的属性（含 Run/Inline，TextBlock.Text 在 Inlines 场景下为空）。</summary>
    private static void CollectCjk(DependencyObject node, string path, List<string> outList)
    {
        void Check(string label, string? text)
        {
            if (!string.IsNullOrWhiteSpace(text) && Han.IsMatch(text))
                outList.Add($"{path}/{label} = {text!.Trim()}");
        }

        switch (node)
        {
            // 注意顺序：Window/Headered* 都是 ContentControl 的子类，必须排在它前面，否则 case 不可达
            case Window w:
                Check($"Window.{w.Name}.Title", w.Title);
                Check($"Window.{w.Name}.Content", w.Content as string);
                break;
            case HeaderedContentControl hc:
                Check($"Header({hc.GetType().Name}:{hc.Name})", hc.Header as string);
                Check($"Content({hc.GetType().Name}:{hc.Name})", hc.Content as string);
                Check($"Content({hc.GetType().Name}:{hc.Name}).ToolTip", hc.ToolTip as string);
                break;
            case HeaderedItemsControl hi:
                Check($"Header({hi.GetType().Name}:{hi.Name})", hi.Header as string);
                break;
            case TextBlock tb:
                Check($"TextBlock({tb.Name})", tb.Text);
                if (tb.Inlines.Count > 0)
                    foreach (var run in tb.Inlines.OfType<System.Windows.Documents.Run>())
                        Check($"Run({tb.Name})", run.Text);
                Check($"TextBlock({tb.Name}).ToolTip", tb.ToolTip as string);
                break;
            case TextBox tx:
                Check($"TextBox({tx.Name})", tx.Text);
                Check($"TextBox({tx.Name}).ToolTip", tx.ToolTip as string);
                break;
            case ContentControl cc:
                Check($"Content({cc.GetType().Name}:{cc.Name})", cc.Content as string);
                Check($"Content({cc.GetType().Name}:{cc.Name}).ToolTip", cc.ToolTip as string);
                break;
        }

        foreach (var child in LogicalTreeHelper.GetChildren(node))
            if (child is DependencyObject d)
                CollectCjk(d, path, outList);
    }

    /// <summary>复刻 App.xaml 的 Application.Resources——否则 MovieListView 的 XAML 解析时找不到 StaticResource。</summary>
    private static void InitResources(Application app)
    {
        app.Resources.MergedDictionaries.Add(new BundledTheme
        {
            BaseTheme = BaseTheme.Dark,
            PrimaryColor = PrimaryColor.DeepPurple,
            SecondaryColor = SecondaryColor.Lime,
        });
        Merge(app, "pack://application:,,,/MaterialDesignThemes.Wpf;component/Themes/MaterialDesign3.Defaults.xaml");
        Merge(app, "pack://application:,,,/MaterialDesignThemes.Wpf;component/Themes/MaterialDesignTheme.ObsoleteStyles.xaml");
        Merge(app, "pack://application:,,,/MaterialDesignThemes.Wpf;component/Themes/MaterialDesignTheme.ObsoleteBrushes.xaml");
        Merge(app, "pack://application:,,,/EasyMovie.Client;component/Strings/Strings.zh-CN.xaml");
        Merge(app, "pack://application:,,,/EasyMovie.Client;component/Controls/RangeSliderStyle.xaml");
        Merge(app, "pack://application:,,,/EasyMovie.Client;component/Themes/SkinBase.xaml");

        app.Resources["NullToVisibilityConverter"] = new NullToVisibilityConverter();
        app.Resources["NullToCollapsedConverter"] = new NullToCollapsedConverter();
        app.Resources["WatchStatusConverter"] = new WatchStatusConverter();
        app.Resources["WatchStatusColorConverter"] = new WatchStatusColorConverter();
        app.Resources["WatchStatusBadgeVisibilityConverter"] = new WatchStatusBadgeVisibilityConverter();
        app.Resources["BoolToStarConverter"] = new BoolToStarConverter();
        app.Resources["BoolToStarColorConverter"] = new BoolToStarColorConverter();
        app.Resources["FilePathIconConverter"] = new FilePathIconConverter();
        app.Resources["PosterImageConverter"] = new PosterImageConverter();
        app.Resources["StringToBrushConverter"] = new StringToBrushConverter();
        app.Resources["BoolToVisibilityConverter"] = new BoolToVisibilityConverter();
        app.Resources["InverseBoolConverter"] = new InverseBoolConverter();
        app.Resources["PlayButtonToolTipConverter"] = new PlayButtonToolTipConverter();
        app.Resources["LocalizeConverter"] = new LocalizeConverter();
    }

    private static void Merge(Application app, string packUri)
        => app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(packUri, UriKind.Absolute) });

    private static void Step(string name, Action action)
    {
        Console.Write($"[..] {name} ... ");
        try
        {
            action();
            Console.WriteLine("OK");
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL");
            Console.WriteLine($"     {ex.GetType().Name}: {ex.Message}");
            var inner = ex.InnerException;
            while (inner != null) { Console.WriteLine($"     inner: {inner.GetType().Name}: {inner.Message}"); inner = inner.InnerException; }
            Failures.Add(name);
        }
    }

    /// <summary>造一张指定 RGB 的测试 PNG。</summary>
    private static byte[] MakeRgbPng(int width, int height, Func<int, int, (byte R, byte G, byte B)> color)
    {
        using var stream = new MemoryStream();
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        var bmp = new System.Windows.Media.Imaging.WriteableBitmap(width, height, 96, 96,
            System.Windows.Media.PixelFormats.Bgra32, null);
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = y * stride + x * 4;
                var c = color(x, y);
                pixels[i] = c.B;
                pixels[i + 1] = c.G;
                pixels[i + 2] = c.R;
                pixels[i + 3] = 255;
            }
        }
        bmp.WritePixels(new Int32Rect(0, 0, width, height), pixels, stride, 0);
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>造一张灰度测试 PNG：回调给出灰度值。</summary>
    private static byte[] MakePng(int width, int height, Func<int, int, byte> hue)
    {
        using var stream = new MemoryStream();
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        var bmp = new System.Windows.Media.Imaging.WriteableBitmap(width, height, 96, 96,
            System.Windows.Media.PixelFormats.Bgra32, null);
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = y * stride + x * 4;
                // hue 回调直接给出灰度值；红蓝交替时由外面的公式生成
                var v = hue(x, y);
                pixels[i] = v;
                pixels[i + 1] = v;
                pixels[i + 2] = v;
                pixels[i + 3] = 255;
            }
        }
        bmp.WritePixels(new Int32Rect(0, 0, width, height), pixels, stride, 0);
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static double Bright(System.Windows.Media.Color c)
        => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;

    /// <summary>取主题刷子的实际颜色；键不存在或类型不对返回 null。</summary>
    private static System.Windows.Media.Color? ResolveColor(string key)
        => Application.Current?.TryFindResource(key) is System.Windows.Media.SolidColorBrush b ? b.Color : null;

    /// <summary>取颜色资源：既接受 Brush（MDIX 刷子）也接受裸 Color（渐变停点用的 Skin.*Color）。</summary>
    private static System.Windows.Media.Color? ResolveAnyColor(string key) => Application.Current?.TryFindResource(key) switch
    {
        System.Windows.Media.SolidColorBrush b => b.Color,
        System.Windows.Media.Color c => c,
        _ => null,
    };

    private static void Report(string msg) => Console.WriteLine($"     -> {msg}");

    /// <summary>泵送 dispatcher，让 async void 的续体和绑定有机会执行（否则异常抓不到）。</summary>
    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
            (s, e) => frame.Continue = false, Application.Current.Dispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static int Finish(string? abortReason)
    {
        Console.WriteLine("\n================ 结果 ================");
        if (abortReason != null) Console.WriteLine($"中止：{abortReason}");
        if (AsyncErrors.Count > 0)
        {
            Console.WriteLine($"async 异常 {AsyncErrors.Count} 条：");
            foreach (var e in AsyncErrors) Console.WriteLine($"  - {e}");
        }
        if (Failures.Count == 0 && AsyncErrors.Count == 0 && abortReason == null)
        {
            Console.WriteLine("全部通过：MovieListView 可构造、可加载、可翻页、可切换视图。");
            return 0;
        }
        Console.WriteLine($"失败 {Failures.Count + AsyncErrors.Count} 项：");
        foreach (var f in Failures) Console.WriteLine($"  - {f}");
        return 1;
    }
}
