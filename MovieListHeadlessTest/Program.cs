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
    private static int Main()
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
