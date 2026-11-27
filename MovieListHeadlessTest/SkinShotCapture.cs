using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EasyMovie.Client;
using EasyMovie.Client.Themes;
using EasyMovie.Client.Views;
using EasyMovie.Core;

namespace MovieListHeadlessTest;

/// <summary>可选截图工具（--skin-shots）：把设置页在 3 种主题 × 5 套皮肤下的外观渲染成 PNG，供人工核对。</summary>
internal static class SkinShotCapture
{
    public static void Run()
    {
        var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "skin-shots");
        Directory.CreateDirectory(dir);

        var originalTheme = AppSettings.Theme;
        var originalSkin = AppSettings.SkinName;
        try
        {
            foreach (var mode in new[] { AppThemeMode.Light, AppThemeMode.Dark })
            {
                App.SetTheme(mode);
                Console.WriteLine($"     -> {mode}: Paper={Hex("MaterialDesignPaper")} Card={Hex("MaterialDesignCardBackground")} Body={Hex("MaterialDesignBody")}");
                foreach (var skin in SkinCatalog.All)
                {
                    App.LoadSkin(skin.Name, App.IsDarkTheme);
                    // 必须放进真实 Window 里 Show 一次：Button 的 ControlTemplate 与 ContentTemplate 是在 Loaded 之后
                    // 才实例化的，纯 Measure/Arrange 的离屏渲染拿不到按钮文字（踩过，不是产品 bug）。
                    var view = new SettingsView();
                    var sizes = new Size(760, 900);
                    var host = new Window
                    {
                        Content = view,
                        Width = sizes.Width,
                        Height = sizes.Height,
                        WindowStyle = WindowStyle.None,
                        ShowInTaskbar = false,
                        ShowActivated = false,
                        Left = -32000,
                        Top = -32000,
                    };
                    // 真实 App 里这块底色来自 MainWindow 的 Background，截图宿主得自己补，否则永远是白底。
                    host.SetResourceReference(Window.BackgroundProperty, "MaterialDesignPaper");
                    host.Show();
                    Pump(120);
                    view.UpdateLayout();

                    var themeBtn = view.FindName("ThemeSystemBtn") as Button;
                    var label = themeBtn != null ? FindFirstText(themeBtn) : null;
                    if (string.IsNullOrWhiteSpace(label))
                        Console.WriteLine($"     !! 主题按钮文字缺失（Content={themeBtn?.Content}）");

                    var bmp = new RenderTargetBitmap((int)sizes.Width, (int)sizes.Height, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(view);
                    host.Close();
                    var path = Path.Combine(dir, $"{mode}-{skin.Name}.png");
                    using var stream = File.Create(path);
                    new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } }.Save(stream);
                    Console.WriteLine($"     -> 截图 {path}");
                }
            }
        }
        finally
        {
            App.SetTheme(originalTheme);
            App.LoadSkin(originalSkin, App.IsDarkTheme);
        }
    }

    private static string Hex(string key)
    {
        if (System.Windows.Application.Current?.TryFindResource(key) is SolidColorBrush b)
            return $"#{b.Color.A:X2}{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}";
        return "缺失";
    }

    /// <summary>泵送 dispatcher：Show() 之后模板/绑定要等一次消息循环才落地。</summary>
    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
            (s, e) => frame.Continue = false, System.Windows.Application.Current.Dispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static string? FindFirstText(DependencyObject root)
    {
        if (root is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text)) return tb.Text;
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindFirstText(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
            if (!string.IsNullOrWhiteSpace(found)) return found;
        }
        return null;
    }
}
