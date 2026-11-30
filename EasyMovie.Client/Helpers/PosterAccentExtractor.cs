using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Serilog;

namespace EasyMovie.Client.Helpers;

/// <summary>
/// 从海报位图提取可用于界面的强调色。
///
/// 为什么不能直接用"最常见的颜色"：海报里大面积是黑边、白字、人物肤色和背景，
/// 直接取众数会得到脏灰或死黑。这里只保留有一定饱和度、亮度适中的像素，
/// 按色相分桶累计权重，再对胜出色做饱和度/亮度归一化——保证任意海报取出的色
/// 都能当 MDIX PrimaryMid 用（白字压得住，且不会刺眼）。
///
/// 黑白海报取不到合格色时返回 null，调用方回退到用户主题。
/// </summary>
public static class PosterAccentExtractor
{
    private const int SampleSize = 32;          // 解码尺寸：32×32 足够取色，解码成本低
    private const int CacheLimit = 256;         // 有界缓存，防止长时间使用后无限增长
    private const double MinSaturation = 0.18;  // 低于此饱和度的像素视为灰/黑白
    private const double MinLightness = 0.12;
    private const double MaxLightness = 0.90;

    private static readonly ConcurrentDictionary<int, Color?> Cache = new();

    /// <summary>按影片 id 取色；命中缓存不再解码。返回 null 表示这张海报没有可用的强调色。</summary>
    public static Color? ForMovie(int movieId, byte[]? posterBytes)
    {
        if (movieId <= 0 || posterBytes is null || posterBytes.Length == 0) return null;
        if (Cache.TryGetValue(movieId, out var cached)) return cached;

        var result = Extract(posterBytes);
        if (Cache.Count >= CacheLimit)
        {
            // 简单有界：满了就整体丢弃。取色是纯计算、可重算，不值得为此实现 LRU。
            Cache.Clear();
        }
        Cache[movieId] = result;
        return result;
    }

    /// <summary>海报文件被替换/删除时清掉该项，避免旧色残留。</summary>
    public static void Invalidate(int movieId) => Cache.TryRemove(movieId, out _);

    public static void ClearCache() => Cache.Clear();

    /// <summary>把任意色归一化为可作 PrimaryMid 的色：保留色相，收敛饱和度与亮度。</summary>
    public static Color Normalize(Color raw)
    {
        var (h, s, _) = ToHsl(raw);
        // 灰/近黑白海报不该被染成红色（hue=0 是 HSL 对无彩色的人为约定）。
        // 低于阈值时统一给一个中性蓝灰，保持"有主题感但不脏"。
        if (s < MinSaturation) return FromHsl(210, 0.35, 0.45);
        // 太艳的色压下来，避免整屏荧光
        var sat = Math.Clamp(s, 0.45, 0.72);
        // Mid 固定在中等亮度：MDIX 会据此派生 Light/Dark，白字始终压得住
        return FromHsl(h, sat, 0.48);
    }

    private static Color? Extract(byte[] bytes)
    {
        try
        {
            var bitmap = Decode(bytes);
            if (bitmap == null) return null;

            var wb = bitmap as WriteableBitmap ?? new WriteableBitmap(bitmap);
            var w = wb.PixelWidth;
            var h = wb.PixelHeight;
            if (w == 0 || h == 0) return null;

            var stride = w * 4;
            var pixels = new byte[stride * h];
            wb.CopyPixels(pixels, stride, 0);

            // 12 个色相桶（每 30°）；权重 = 饱和度 × 离中间亮度的距离惩罚
            var weights = new double[12];
            var sumsR = new double[12];
            var sumsG = new double[12];
            var sumsB = new double[12];

            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var i = y * stride + x * 4;
                    if (pixels[i + 3] < 128) continue;
                    var c = Color.FromRgb(pixels[i + 2], pixels[i + 1], pixels[i]);
                    var (hue, sat, light) = ToHsl(c);
                    if (sat < MinSaturation || light < MinLightness || light > MaxLightness) continue;

                    var bucket = Math.Min(11, (int)(hue / 30.0));
                    var weight = sat * (1.0 - Math.Abs(light - 0.5));
                    weights[bucket] += weight;
                    sumsR[bucket] += c.R * weight;
                    sumsG[bucket] += c.G * weight;
                    sumsB[bucket] += c.B * weight;
                }
            }

            var best = -1;
            var bestWeight = 0.0;
            for (var b = 0; b < 12; b++)
                if (weights[b] > bestWeight) { bestWeight = weights[b]; best = b; }

            // 没有足够的有色像素（黑白海报 / 纯色块）→ 不驱动主题
            if (best < 0 || bestWeight < 2.0) return null;

            var raw = Color.FromRgb(
                (byte)Math.Clamp(sumsR[best] / bestWeight, 0, 255),
                (byte)Math.Clamp(sumsG[best] / bestWeight, 0, 255),
                (byte)Math.Clamp(sumsB[best] / bestWeight, 0, 255));
            return Normalize(raw);
        }
        catch (Exception ex)
        {
            // 取色失败不该影响打开影片——静默降级到用户主题，只留痕
            Log.Warning(ex, "海报取色失败，回退用户主题");
            return null;
        }
    }

    private static BitmapSource? Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.DecodePixelWidth = SampleSize;
        image.DecodePixelHeight = SampleSize;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static (double H, double S, double L) ToHsl(Color c)
    {
        var r = c.R / 255.0;
        var g = c.G / 255.0;
        var b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2.0;
        var d = max - min;
        if (d < 1e-6) return (0, 0, l);

        // 分母在 l→0 或 l→1 时趋近 0，必须兜底，否则近黑/近白会被算出假饱和度。
        var denom = 1.0 - Math.Abs(2.0 * l - 1.0);
        if (denom < 1e-6) return (0, 0, l);
        var s = d / denom;
        double h;
        if (max == r) h = ((g - b) / d + (g < b ? 6 : 0));
        else if (max == g) h = (b - r) / d + 2;
        else h = (r - g) / d + 4;
        return (h * 60.0, s, l);
    }

    private static Color FromHsl(double hue, double sat, double light)
    {
        hue = ((hue % 360) + 360) % 360;
        var c = (1.0 - Math.Abs(2.0 * light - 1.0)) * sat;
        var x = c * (1.0 - Math.Abs((hue / 60.0) % 2.0 - 1.0));
        var m = light - c / 2.0;

        double r, g, b;
        switch ((int)(hue / 60.0))
        {
            case 0: (r, g, b) = (c, x, 0); break;
            case 1: (r, g, b) = (x, c, 0); break;
            case 2: (r, g, b) = (0, c, x); break;
            case 3: (r, g, b) = (0, x, c); break;
            case 4: (r, g, b) = (x, 0, c); break;
            default: (r, g, b) = (c, 0, x); break;
        }
        return Color.FromRgb(
            (byte)Math.Clamp((r + m) * 255, 0, 255),
            (byte)Math.Clamp((g + m) * 255, 0, 255),
            (byte)Math.Clamp((b + m) * 255, 0, 255));
    }
}
