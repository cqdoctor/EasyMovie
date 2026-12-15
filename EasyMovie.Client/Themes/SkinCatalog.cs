using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using MaterialDesignColors;

namespace EasyMovie.Client.Themes;

/// <summary>
/// 一套皮肤的完整令牌（全部浅色）。
/// 这里只放"一组颜色 + 圆角 + 字体 + 阴影"这类纯数据，界面统一用 DynamicResource 消费；
/// 新增/替换皮肤只需改 <see cref="SkinCatalog.All"/>，设置页与换肤逻辑都不用动。
/// </summary>
public sealed class SkinDescriptor : INotifyPropertyChanged
{
    private bool _isSelected;

    /// <summary>持久化标识（写入 settings.json 的 SkinName），只允许 ASCII。</summary>
    public required string Name { get; init; }

    /// <summary>界面文案键（中英词典成对存在）。</summary>
    public required string DisplayKey { get; init; }

    /// <summary>设置页色板圆点。取主色，避免再造一份颜色。</summary>
    public Color Accent { get; init; }
    public Color Accent2 { get; init; }

    /// <summary>窗口底色与两处柔光（径向渐变叠加在底色之上，均为浅色）。</summary>
    public required Color WindowBackground { get; init; }
    public Color GlowStart { get; init; }
    public Color GlowEnd { get; init; }

    /// <summary>卡片底色/描边：A 为半透明白，B 纯白，C 暖白。</summary>
    public required Color CardBackground { get; init; }
    public Color CardBorder { get; init; }

    public Color SidebarBackground { get; init; }
    public Color ContentBackground { get; init; }
    public Color TitleBarBackground { get; init; }
    public Color TitleBarForeground { get; init; }
    public Color StatusBarBackground { get; init; }

    /// <summary>首页问候卡（hero）/ 统计页高亮卡：B 用主色实底白字，A/C 浅底深字。</summary>
    public Color HeroStart { get; init; }
    public Color HeroEnd { get; init; }
    public bool SolidHero { get; init; }
    public Color HeroForeground { get; init; }
    public Color HeroSubForeground { get; init; }

    /// <summary>卡片圆角（A 18 / B 22 / C 14）。</summary>
    public double CardRadius { get; init; }

    /// <summary>标题与数值字体（C 用衬线，A/B 用系统无衬线）。</summary>
    public string DisplayFontFamily { get; init; } = "Segoe UI, Microsoft YaHei UI, PingFang SC";

    /// <summary>统计卡数值字号（B 最大）。</summary>
    public double StatValueFontSize { get; init; } = 26;

    /// <summary>卡片柔和阴影参数（C 为 0 = 无阴影）。</summary>
    public Color ShadowColor { get; init; }
    public double ShadowOpacity { get; init; }
    public double ShadowBlur { get; init; }
    public double ShadowDepth { get; init; }

    /// <summary>标题栏顶部强调条：B 为 4px 主色实条，其余透明。</summary>
    public bool AccentTopBar { get; init; }

    /// <summary>内容区留白（C 最大）。</summary>
    public double ContentPadding { get; init; } = 24;

    /// <summary>条形图轨道色。</summary>
    public Color Track { get; init; }

    /// <summary>列表行三态底色：常态 / 悬停 / 选中。A 行透明、B 纯白、C 暖白，悬停与选中用主色微透。</summary>
    public Color RowBackground { get; init; }
    public Color RowHover { get; init; }
    public Color RowSelected { get; init; }

    /// <summary>滚动条胶囊 thumb 的常态/悬停色（半透明主色），以及滚动条宽度（9px 胶囊）。</summary>
    public Color ScrollBarThumb { get; init; }
    public Color ScrollBarThumbHover { get; init; }
    public double ScrollBarWidth { get; init; } = 9;

    /// <summary>MaterialDesign 主次色（按钮/进度条等原生控件的取色来源）。</summary>
    public PrimaryColor Primary { get; init; }
    public SecondaryColor Secondary { get; init; }

    /// <summary>当前是否被选中。设置页用它画明确的勾选与加粗，不再靠透明度暗示。</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>窗口背景：底色 + 两处径向柔光（浅色，不含任何深底）。</summary>
    public Brush BackdropBrush => BuildBackdrop();

    /// <summary>设置页色板圆点。</summary>
    public Brush SwatchBrush => Frozen(Accent);

    public Brush CardBackgroundBrush => Frozen(CardBackground);
    public Brush CardBorderBrush => Frozen(CardBorder);
    public Brush SidebarBrush => Frozen(SidebarBackground);
    public Brush ContentBrush => Frozen(ContentBackground);
    public Brush TitleBarBrush => Frozen(TitleBarBackground);
    public Brush TitleBarTextBrush => Frozen(TitleBarForeground);
    public Brush StatusBarBrush => Frozen(StatusBarBackground);
    public Brush TrackBrush => Frozen(Track);

    public Brush RowBackgroundBrush => Frozen(RowBackground);
    public Brush RowHoverBrush => Frozen(RowHover);
    public Brush RowSelectedBrush => Frozen(RowSelected);

    public Brush ScrollBarThumbBrush => Frozen(ScrollBarThumb);
    public Brush ScrollBarThumbHoverBrush => Frozen(ScrollBarThumbHover);

    /// <summary>标题栏顶部强调条；A/C 透明（用透明刷而不是改布局高度）。</summary>
    public Brush TopAccentBrush => Frozen(AccentTopBar ? Accent : Colors.Transparent);

    /// <summary>统计数值：<see cref="GradientValue"/> 的皮肤用主色→次色渐变，其余用主色实色。</summary>
    public bool GradientValue { get; init; }

    public Brush ValueBrush
    {
        get
        {
            if (!GradientValue) return Frozen(Accent);
            var brush = new LinearGradientBrush(Accent, Accent2, new Point(0, 0.5), new Point(1, 0.5));
            brush.Freeze();
            return brush;
        }
    }

    public Brush HeroBackgroundBrush
    {
        get
        {
            if (SolidHero) return Frozen(Accent);
            var brush = new LinearGradientBrush(HeroStart, HeroEnd, new Point(0, 0), new Point(1, 1));
            brush.Freeze();
            return brush;
        }
    }

    public Brush HeroForegroundBrush => Frozen(HeroForeground);
    public Brush HeroSubForegroundBrush => Frozen(HeroSubForeground);

    public FontFamily DisplayFont => new(DisplayFontFamily);

    /// <summary>卡片阴影。C 的 BlurRadius=0 即"无阴影"，避免每个皮肤写一套样式分支。</summary>
    public Effect CardShadowEffect
    {
        get
        {
            var effect = new DropShadowEffect
            {
                Color = ShadowColor,
                Opacity = ShadowOpacity,
                BlurRadius = ShadowBlur,
                ShadowDepth = ShadowDepth,
                Direction = 270,
                RenderingBias = RenderingBias.Performance,
            };
            effect.Freeze();
            return effect;
        }
    }

    private Brush BuildBackdrop()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            Frozen(WindowBackground), null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
        group.Children.Add(Glow(GlowStart, new Point(0.06, 0), 0.95, 0.85));
        group.Children.Add(Glow(GlowEnd, new Point(0.98, 0.02), 0.9, 0.8));

        var brush = new DrawingBrush(group)
        {
            Stretch = Stretch.Fill,
            Viewbox = new Rect(0, 0, 1, 1),
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
        };
        brush.Freeze();
        return brush;
    }

    private static GeometryDrawing Glow(Color color, Point center, double radiusX, double radiusY)
    {
        var brush = new RadialGradientBrush(color, Color.FromArgb(0, color.R, color.G, color.B))
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            Center = center,
            GradientOrigin = center,
            RadiusX = radiusX,
            RadiusY = radiusY,
        };
        return new GeometryDrawing(brush, null, new RectangleGeometry(new Rect(0, 0, 1, 1)));
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// <summary>皮肤目录：唯一数据源。设置页列表、标题栏/卡片/字体令牌都从这里取。</summary>
public static class SkinCatalog
{
    /// <summary>默认皮肤（旧配置无法判定时也回落到它）。</summary>
    public const string DefaultName = "Glass";

    public static readonly IReadOnlyList<SkinDescriptor> All = new[]
    {
        // A · 玻璃柔光：紫蓝柔光底 + 半透明白卡片 + 主色渐变数值
        new SkinDescriptor
        {
            Name = "Glass",
            DisplayKey = "Settings_SkinGlass",
            Accent = Rgb(0x6C, 0x5C, 0xE7),
            Accent2 = Rgb(0x4A, 0x90, 0xE2),
            WindowBackground = Rgb(0xF2, 0xF3, 0xF7),
            GlowStart = Rgb(0xE9, 0xE2, 0xFF),
            GlowEnd = Rgb(0xDC, 0xEC, 0xFF),
            CardBackground = Argb(0xB3, 0xFF, 0xFF, 0xFF),
            CardBorder = Argb(0x8C, 0xFF, 0xFF, 0xFF),
            SidebarBackground = Argb(0xB3, 0xFF, 0xFF, 0xFF),
            ContentBackground = Argb(0x00, 0xFF, 0xFF, 0xFF),
            TitleBarBackground = Argb(0xCC, 0xFF, 0xFF, 0xFF),
            TitleBarForeground = Rgb(0x2B, 0x2C, 0x40),
            StatusBarBackground = Argb(0xB3, 0xFF, 0xFF, 0xFF),
            HeroStart = Rgb(0xFF, 0xFF, 0xFF),
            HeroEnd = Rgb(0xE9, 0xE2, 0xFF),
            HeroForeground = Rgb(0x2B, 0x2C, 0x40),
            HeroSubForeground = Rgb(0x7B, 0x7F, 0x98),
            CardRadius = 18,
            StatValueFontSize = 26,
            GradientValue = true,
            ShadowColor = Rgb(0x56, 0x52, 0xA8),
            ShadowOpacity = 0.14,
            ShadowBlur = 28,
            ShadowDepth = 4,
            ContentPadding = 24,
            Track = Argb(0x21, 0x6C, 0x5C, 0xE7),
            // 行：透明底 + 紫 8% 悬停 / 紫 15% 选中
            RowBackground = Argb(0x00, 0xFF, 0xFF, 0xFF),
            RowHover = Argb(0x14, 0x6C, 0x5C, 0xE7),
            RowSelected = Argb(0x26, 0x6C, 0x5C, 0xE7),
            // 滚动条：主色半透明胶囊
            ScrollBarThumb = Argb(0x73, 0x6C, 0x5C, 0xE7),
            ScrollBarThumbHover = Argb(0xB3, 0x6C, 0x5C, 0xE7),
            ScrollBarWidth = 9,
            Primary = PrimaryColor.DeepPurple,
            Secondary = SecondaryColor.Blue,
        },
        // B · Bento 强调：暖白底 + 纯白大圆角卡 + 电光蓝/珊瑚强调 + 顶部蓝条
        new SkinDescriptor
        {
            Name = "Bento",
            DisplayKey = "Settings_SkinBento",
            Accent = Rgb(0x1F, 0x6B, 0xFF),
            Accent2 = Rgb(0xFF, 0x7A, 0x59),
            WindowBackground = Rgb(0xFB, 0xF7, 0xF2),
            GlowStart = Rgb(0xEE, 0xF2, 0xFF),
            GlowEnd = Rgb(0xFF, 0xF1, 0xEA),
            CardBackground = Rgb(0xFF, 0xFF, 0xFF),
            CardBorder = Rgb(0xED, 0xE6, 0xDA),
            SidebarBackground = Rgb(0xFB, 0xF8, 0xF2),
            ContentBackground = Rgb(0xFB, 0xF7, 0xF2),
            TitleBarBackground = Rgb(0xFB, 0xF8, 0xF2),
            TitleBarForeground = Rgb(0x10, 0x15, 0x22),
            StatusBarBackground = Rgb(0xFB, 0xF8, 0xF2),
            HeroStart = Rgb(0x1F, 0x6B, 0xFF),
            HeroEnd = Rgb(0x1F, 0x6B, 0xFF),
            SolidHero = true,
            HeroForeground = Colors.White,
            HeroSubForeground = Argb(0xCC, 0xFF, 0xFF, 0xFF),
            CardRadius = 22,
            StatValueFontSize = 32,
            ShadowColor = Rgb(0x40, 0x2F, 0x1E),
            ShadowOpacity = 0.055,
            ShadowBlur = 10,
            ShadowDepth = 2,
            AccentTopBar = true,
            ContentPadding = 22,
            Track = Rgb(0xED, 0xEF, 0xF5),
            // 行：纯白 + 蓝 10% 悬停 / 蓝 20% 选中
            RowBackground = Rgb(0xFF, 0xFF, 0xFF),
            RowHover = Argb(0x1A, 0x1F, 0x6B, 0xFF),
            RowSelected = Argb(0x33, 0x1F, 0x6B, 0xFF),
            // 滚动条：主色半透明胶囊
            ScrollBarThumb = Argb(0x73, 0x1F, 0x6B, 0xFF),
            ScrollBarThumbHover = Argb(0xB3, 0x1F, 0x6B, 0xFF),
            ScrollBarWidth = 9,
            Primary = PrimaryColor.Blue,
            Secondary = SecondaryColor.DeepOrange,
        },
        // C · 暖白极简：暖白底 + 奶油白卡 + 鼠尾草绿/陶土 + 衬线标题与数字 + 无阴影
        new SkinDescriptor
        {
            Name = "Warm",
            DisplayKey = "Settings_SkinWarm",
            Accent = Rgb(0x6F, 0x80, 0x65),
            Accent2 = Rgb(0xC0, 0x7A, 0x5A),
            WindowBackground = Rgb(0xF7, 0xF3, 0xEC),
            GlowStart = Rgb(0xF2, 0xEC, 0xE0),
            GlowEnd = Rgb(0xEE, 0xF1, 0xE9),
            CardBackground = Rgb(0xFF, 0xFD, 0xF8),
            CardBorder = Rgb(0xE4, 0xDB, 0xCE),
            SidebarBackground = Rgb(0xF7, 0xF2, 0xE9),
            ContentBackground = Rgb(0xF7, 0xF3, 0xEC),
            TitleBarBackground = Rgb(0xF7, 0xF2, 0xE9),
            TitleBarForeground = Rgb(0x2F, 0x2A, 0x24),
            StatusBarBackground = Rgb(0xF7, 0xF2, 0xE9),
            HeroStart = Rgb(0xFF, 0xFD, 0xF8),
            HeroEnd = Rgb(0xFF, 0xFD, 0xF8),
            HeroForeground = Rgb(0x2F, 0x2A, 0x24),
            HeroSubForeground = Rgb(0x8B, 0x82, 0x76),
            CardRadius = 14,
            DisplayFontFamily = "Songti SC, Noto Serif CJK SC, Georgia, Times New Roman",
            StatValueFontSize = 27,
            ShadowColor = Rgb(0x5C, 0x4A, 0x34),
            ShadowOpacity = 0,
            ShadowBlur = 0,
            ShadowDepth = 0,
            ContentPadding = 30,
            Track = Rgb(0xE4, 0xDB, 0xCE),
            // 行：暖白 + 鼠尾草 12% 悬停 / 20% 选中
            RowBackground = Rgb(0xFF, 0xFD, 0xF8),
            RowHover = Argb(0x1F, 0x6F, 0x80, 0x65),
            RowSelected = Argb(0x33, 0x6F, 0x80, 0x65),
            // 滚动条：主色半透明胶囊
            ScrollBarThumb = Argb(0x73, 0x6F, 0x80, 0x65),
            ScrollBarThumbHover = Argb(0xB3, 0x6F, 0x80, 0x65),
            ScrollBarWidth = 9,
            Primary = PrimaryColor.Green,
            Secondary = SecondaryColor.DeepOrange,
        },
    };

    public static SkinDescriptor Get(string? name)
        => All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
           ?? All[0];

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

    private static Color Argb(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);
}
