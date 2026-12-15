using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EasyMovie.Client.Views;
using EasyMovie.Core.Enums;
using EasyMovie.Core.Models;
using Serilog;

namespace EasyMovie.Client;

/// <summary>
/// --screenshot 自动化截图模式（仅供 CI / 本地界面验证，不参与任何业务路径）。
///
/// 用法：
///   EasyMovie.Client.exe --screenshot --skin=A --view=home --out=screenshots/A-home.png [--seed-demo]
///
/// 参数：
///   --skin       A / B / C（也接受 Glass / Bento / Warm），对应三套皮肤；
///   --view       home / movies / settings，指定要渲染的页面；
///   --out        输出 PNG 路径；缺省为 screenshots/{skin}-{view}.png；
///   --seed-demo  数据库为空时写入演示影片，让首页/列表有真实数据（列表行色与滚动条需要行）。
///
/// 渲染方式：软件渲染 + RenderTargetBitmap 直接渲染主窗口，不依赖桌面可见性/前台状态。
/// </summary>
public sealed class ScreenCaptureMode
{
    private static readonly TimeSpan MainWindowTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan VisualTimeout = TimeSpan.FromSeconds(20);

    /// <summary>--skin 的原始标识（A/B/C 或皮肤名），用于输出文件名。</summary>
    public required string Skin { get; init; }

    /// <summary>持久化皮肤名（Glass/Bento/Warm），用于 AppSettings.SkinName。</summary>
    public required string SkinName { get; init; }

    /// <summary>home / movies / settings。</summary>
    public required string View { get; init; }

    /// <summary>输出 PNG 路径（可相对，按当前工作目录解析）。</summary>
    public required string OutputPath { get; init; }

    /// <summary>是否写入演示影片。</summary>
    public bool SeedDemo { get; init; }

    /// <summary>view 参数 → MainWindow.NavigateTo 的页面标识。</summary>
    private string PageTag => View switch
    {
        "movies" => "Movies",
        "settings" => "Settings",
        _ => "Dashboard",
    };

    /// <summary>解析命令行；未带 --screenshot 时返回 null（普通启动路径完全不受影响）。</summary>
    public static ScreenCaptureMode? TryParse(string[] args)
    {
        var enabled = false;
        var seedDemo = false;
        string? skinArg = null;
        string? viewArg = null;
        string? outArg = null;

        foreach (var arg in args)
        {
            if (string.Equals(arg, "--screenshot", StringComparison.OrdinalIgnoreCase))
                enabled = true;
            else if (arg.StartsWith("--skin=", StringComparison.OrdinalIgnoreCase))
                skinArg = arg["--skin=".Length..];
            else if (arg.StartsWith("--view=", StringComparison.OrdinalIgnoreCase))
                viewArg = arg["--view=".Length..];
            else if (arg.StartsWith("--out=", StringComparison.OrdinalIgnoreCase))
                outArg = arg["--out=".Length..];
            else if (string.Equals(arg, "--seed-demo", StringComparison.OrdinalIgnoreCase))
                seedDemo = true;
        }

        if (!enabled) return null;

        var skinRaw = string.IsNullOrWhiteSpace(skinArg) ? "A" : skinArg.Trim();
        // NormalizeSkinName 已把 A/B/C 与历史皮肤名归一化到三套当前皮肤。
        var skinName = AppSettings.NormalizeSkinName(skinRaw);
        var skinToken = skinRaw.Length == 1 ? skinRaw.ToUpperInvariant() : skinName;

        var view = (viewArg ?? "home").Trim().ToLowerInvariant() switch
        {
            "movies" => "movies",
            "settings" => "settings",
            _ => "home",
        };

        var output = string.IsNullOrWhiteSpace(outArg)
            ? Path.Combine("screenshots", $"{skinToken}-{view}.png")
            : outArg.Trim();

        return new ScreenCaptureMode
        {
            Skin = skinToken,
            SkinName = skinName,
            View = view,
            OutputPath = output,
            SeedDemo = seedDemo,
        };
    }

    /// <summary>
    /// 数据库为空时写入一批演示影片。仅在 --seed-demo 下调用，且启动期同步执行，
    /// 保证首页预热（DashboardView.EnsureDataLoadedAsync）读到的是有数据的库。
    /// </summary>
    public static void EnsureDemoData()
    {
        try
        {
            // 首次运行需要建表/迁移；截图模式允许同步等待，换取后续页面数据稳定。
            DbHelper.WarmupAsync().GetAwaiter().GetResult();

            using var ctx = DbHelper.CreateContext();
            if (ctx.Movies.Any()) return;

            var categories = new[] { "剧情", "科幻", "动画", "悬疑" }
                .Select(name => new Category { Name = name })
                .ToList();
            ctx.Categories.AddRange(categories);
            ctx.SaveChanges();

            // 26 部：列表每页 20 部，必然出现纵向滚动条；状态/评分/收藏/分类分布让列表不再是空白。
            var seeds = new (string Title, string OriginalTitle, int Year, string Director, string Country, int Runtime,
                double ExternalRating, int? Rating, WatchStatus Status, bool Favorite, string Synopsis)[]
            {
                ("霸王别姬", "Farewell My Concubine", 1993, "陈凯歌", "中国大陆", 171, 9.6, 10, WatchStatus.Watched, true, "两位京剧伶人半个世纪的悲欢离合。"),
                ("肖申克的救赎", "The Shawshank Redemption", 1994, "弗兰克·德拉邦特", "美国", 142, 9.7, 10, WatchStatus.Watched, true, "希望让人自由。"),
                ("星际穿越", "Interstellar", 2014, "克里斯托弗·诺兰", "美国", 169, 9.4, 9, WatchStatus.Watched, true, "跨越星际的父女之情与人类迁徙。"),
                ("千与千寻", "Spirited Away", 2001, "宫崎骏", "日本", 125, 9.4, 9, WatchStatus.Watched, true, "少女在神灵世界的成长之旅。"),
                ("盗梦空间", "Inception", 2010, "克里斯托弗·诺兰", "美国", 148, 9.4, 9, WatchStatus.Watched, false, "潜入梦境深处的意识窃贼。"),
                ("楚门的世界", "The Truman Show", 1998, "彼得·威尔", "美国", 103, 9.4, 9, WatchStatus.Watched, false, "一个人的一生是否只是一场节目。"),
                ("泰坦尼克号", "Titanic", 1997, "詹姆斯·卡梅隆", "美国", 194, 9.5, 8, WatchStatus.Watched, false, "冰海沉船上的爱情与抉择。"),
                ("这个杀手不太冷", "Léon", 1994, "吕克·贝松", "法国", 110, 9.4, 9, WatchStatus.Watched, true, "职业杀手与少女的相依为命。"),
                ("阿甘正传", "Forrest Gump", 1994, "罗伯特·泽米吉斯", "美国", 142, 9.5, 9, WatchStatus.Watched, false, "傻子阿甘眼中的美国当代史。"),
                ("让子弹飞", "Let the Bullets Fly", 2010, "姜文", "中国大陆", 132, 9.0, 8, WatchStatus.Watched, false, "土匪、县长与恶霸的鹅城博弈。"),
                ("流浪地球2", "The Wandering Earth II", 2023, "郭帆", "中国大陆", 173, 8.3, 8, WatchStatus.Watched, false, "太阳危机下的人类行星发动机计划。"),
                ("沙丘2", "Dune: Part Two", 2024, "丹尼斯·维伦纽瓦", "美国", 166, 8.3, 8, WatchStatus.Watched, false, "保罗在厄拉科斯的复仇与觉醒。"),
                ("奥本海默", "Oppenheimer", 2023, "克里斯托弗·诺兰", "美国", 180, 8.9, 9, WatchStatus.Watched, true, "原子弹之父的荣耀与审判。"),
                ("蜘蛛侠：纵横宇宙", "Spider-Man: Across the Spider-Verse", 2023, "华金·多斯·桑托斯", "美国", 140, 8.5, 8, WatchStatus.Watched, false, "迈尔斯穿越多元宇宙寻找自我。"),
                ("哈尔的移动城堡", "Howl's Moving Castle", 2004, "宫崎骏", "日本", 119, 9.1, 9, WatchStatus.Watched, false, "被诅咒的少女与移动城堡。"),
                ("花样年华", "In the Mood for Love", 2000, "王家卫", "中国香港", 98, 8.8, 9, WatchStatus.Watched, false, "狭窄楼道里克制的暧昧与错过。"),
                ("无间道", "Infernal Affairs", 2002, "刘伟强", "中国香港", 101, 9.3, 9, WatchStatus.Watched, false, "警匪互派卧底的宿命对决。"),
                ("大话西游之大圣娶亲", "A Chinese Odyssey Part Two", 1995, "刘镇伟", "中国香港", 95, 9.2, 8, WatchStatus.Watched, false, "至尊宝与紫霞的时空爱情。"),
                ("疯狂的石头", "Crazy Stone", 2006, "宁浩", "中国大陆", 106, 8.6, 8, WatchStatus.Watched, false, "一块翡翠引发的多线黑色喜剧。"),
                ("海边的曼彻斯特", "Manchester by the Sea", 2016, "肯尼斯·洛纳根", "美国", 137, 8.6, 8, WatchStatus.Watched, false, "无法与过去和解的男人。"),
                ("请以你的名字呼唤我", "Call Me by Your Name", 2017, "卢卡·瓜达尼诺", "意大利", 132, 8.9, null, WatchStatus.WantToWatch, false, "意大利夏日里的初恋。"),
                ("燃烧", "Burning", 2018, "李沧东", "韩国", 148, 7.9, null, WatchStatus.WantToWatch, false, "青年、女孩与神秘富人的三角。"),
                ("驾驶我的车", "Drive My Car", 2021, "滨口龙介", "日本", 179, 8.0, null, WatchStatus.WantToWatch, false, "舞台剧导演与司机的公路对话。"),
                ("坠落的审判", "Anatomy of a Fall", 2023, "茹斯汀·特里耶", "法国", 151, 8.5, null, WatchStatus.WantToWatch, false, "一场死亡背后的婚姻审判。"),
                ("周处除三害", "The Pig, the Snake and the Pigeon", 2023, "黄精甫", "中国台湾", 134, 8.1, null, WatchStatus.WantToWatch, false, "通缉犯的荒诞救赎之路。"),
                ("机器人之梦", "Robot Dreams", 2023, "巴勃罗·贝格尔", "西班牙", 102, 9.0, null, WatchStatus.WantToWatch, false, "一只狗与机器人的无声友谊。"),
            };

            var now = DateTime.UtcNow;
            var movies = new List<Movie>(seeds.Length);
            for (var i = 0; i < seeds.Length; i++)
            {
                var s = seeds[i];
                movies.Add(new Movie
                {
                    Title = s.Title,
                    OriginalTitle = s.OriginalTitle,
                    Year = s.Year,
                    Director = s.Director,
                    Country = s.Country,
                    Runtime = s.Runtime,
                    Synopsis = s.Synopsis,
                    CategoryId = categories[i % categories.Count].Id,
                    ExternalRating = s.ExternalRating,
                    RatingSource = "seed",
                    Rating = s.Rating,
                    WatchStatus = s.Status,
                    WatchDate = s.Status == WatchStatus.Watched ? now.AddDays(-(i * 2 + 1)) : null,
                    IsFavorite = s.Favorite,
                    CreatedAt = now.AddDays(-(i * 3 + 1)),
                    UpdatedAt = now.AddDays(-(i * 3 + 1)),
                });
            }

            ctx.Movies.AddRange(movies);
            ctx.SaveChanges();
            App.LogStartup($"截图演示数据已写入: {movies.Count} 部影片 / {categories.Count} 个分类");
        }
        catch (Exception ex)
        {
            // 数据写不进去时截图会因列表为空而报错，这里只需留痕，不阻断进程启动（便于抓日志）。
            App.LogStartup("截图演示数据写入失败: " + ex.Message);
        }
    }

    /// <summary>等待主窗口加载 → 切到目标页 → 等待数据 → 渲染 PNG → 退出进程。</summary>
    public async Task RunAsync()
    {
        var originalSkin = AppSettings.SkinName;
        var exitCode = 0;
        try
        {
            var window = await WaitForMainWindowAsync();

            window.NavigateTo(PageTag);
            await WaitForPageReadyAsync(window);

            // 让布局与渲染队列跑完再取图（软件渲染下 RenderTargetBitmap 直接读可视树）。
            window.UpdateLayout();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            window.UpdateLayout();

            SavePng(window, OutputPath);
            App.LogStartup($"截图完成: skin={Skin} view={View} -> {Path.GetFullPath(OutputPath)}");
            Log.Information("截图完成: {Path}", Path.GetFullPath(OutputPath));
        }
        catch (Exception ex)
        {
            exitCode = 1;
            App.LogStartup($"截图失败(skin={Skin}, view={View}): {ex}");
            Log.Error(ex, "截图失败: skin={Skin} view={View}", Skin, View);
        }
        finally
        {
            // 截图模式会临时改 SkinName（设置页选中态需要它），退出前还原，避免污染本机配置。
            try { AppSettings.SkinName = originalSkin; } catch { /* 退出路径尽力而为 */ }
        }

        Application.Current.Shutdown(exitCode);
    }

    private static async Task<MainWindow> WaitForMainWindowAsync()
    {
        var deadline = DateTime.UtcNow + MainWindowTimeout;
        while (DateTime.UtcNow < deadline)
        {
            var window = Application.Current?.MainWindow as MainWindow
                         ?? Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault();
            if (window != null && window.IsLoaded)
                return window;
            await Task.Delay(50);
        }
        throw new TimeoutException($"主窗口 {MainWindowTimeout.TotalSeconds:0} 秒内未完成加载");
    }

    private async Task WaitForPageReadyAsync(MainWindow window)
    {
        if (View == "movies")
        {
            var listView = await WaitForVisualAsync<MovieListView>(window);
            var grid = await WaitForVisualAsync<DataGrid>(listView);

            var deadline = DateTime.UtcNow + VisualTimeout;
            while (grid.Items.Count == 0 && DateTime.UtcNow < deadline)
                await Task.Delay(100);

            if (grid.Items.Count == 0)
                throw new InvalidOperationException("影片列表 20 秒内仍无数据（演示数据未写入？）");

            // 选中首行：既走真实 SelectionChanged/详情加载链路，也让选中行色进入截图。
            grid.SelectedIndex = 0;
            await Task.Delay(1200);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            return;
        }

        // 首页统计卡与设置页控件都由 Loaded 后的异步任务填充，给足稳定时间再取图。
        await Task.Delay(View == "settings" ? 1800 : 2600);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static async Task<T> WaitForVisualAsync<T>(DependencyObject root) where T : DependencyObject
    {
        var deadline = DateTime.UtcNow + VisualTimeout;
        while (DateTime.UtcNow < deadline)
        {
            var found = FindDescendant<T>(root);
            if (found != null) return found;
            await Task.Delay(100);
        }
        throw new TimeoutException($"未在可视树中找到 {typeof(T).Name}");
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private static void SavePng(Window window, string outputPath)
    {
        // 必须渲染 Window 本身而不是 Content：窗口 Background（皮肤底色）画在 Window 上，
        // 只渲染 Content 会让半透明皮肤的内容区变成透明。
        var pixelWidth = (int)Math.Ceiling(window.ActualWidth);
        var pixelHeight = (int)Math.Ceiling(window.ActualHeight);
        if (pixelWidth <= 0 || pixelHeight <= 0)
            throw new InvalidOperationException($"主窗口尺寸异常: {pixelWidth}x{pixelHeight}");

        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        var fullPath = Path.GetFullPath(outputPath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using var stream = File.Create(fullPath);
        encoder.Save(stream);
    }
}
