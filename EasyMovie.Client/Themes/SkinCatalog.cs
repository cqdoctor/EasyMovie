using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Media;
using MaterialDesignColors;

namespace EasyMovie.Client.Themes;

/// <summary>
/// 一套皮肤的完整描述。明暗不再是皮肤：每套皮肤只提供主色、次色，
/// 以及“标题栏 / 数值强调”在浅色与深色下的两组固定色值。
/// 新增皮肤只需往 <see cref="SkinCatalog.All"/> 加一行，设置页与换肤逻辑都不用改。
/// </summary>
public sealed record SkinDescriptor(
    string Name,
    string DisplayKey,
    string SwatchHex,
    string TitleBarLightHex,
    string TitleBarDarkHex,
    string ValueLightHex,
    string ValueDarkHex,
    PrimaryColor Primary,
    SecondaryColor Secondary) : INotifyPropertyChanged
{
    private bool _isSelected;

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

    /// <summary>标题栏底色与文字色：浅色主题用浅色识别色 + 深字，深色主题用深色识别色 + 白字。</summary>
    public (Color Background, Color Foreground) TitleBarColors(bool dark)
    {
        var bg = ParseHex(dark ? TitleBarDarkHex : TitleBarLightHex);
        var fg = Luminance(bg) > 0.55
            ? Color.FromRgb(0x1F, 0x1F, 0x1F)
            : Colors.White;
        return (bg, fg);
    }

    /// <summary>统计卡数值的强调色：浅色主题取深调、深色主题取浅调，保证与中性卡底有足够对比。</summary>
    public Color ValueColor(bool dark) => ParseHex(dark ? ValueDarkHex : ValueLightHex);

    /// <summary>设置页色板圆点。</summary>
    public Brush SwatchBrush
    {
        get
        {
            var brush = new SolidColorBrush(ParseHex(SwatchHex));
            brush.Freeze();
            return brush;
        }
    }

    private static Color ParseHex(string hex)
    {
        var s = hex.TrimStart('#');
        if (s.Length == 8) s = s[2..]; // 兼容 #AARRGGBB
        return Color.FromRgb(
            Convert.ToByte(s[0..2], 16),
            Convert.ToByte(s[2..4], 16),
            Convert.ToByte(s[4..6], 16));
    }

    /// <summary>人眼感知亮度（sRGB 加权），用于决定白字还是黑字。</summary>
    private static double Luminance(Color c)
        => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
}

/// <summary>皮肤目录：唯一数据源。设置页列表、标题栏派生、MDIX 主次色都从这里取。</summary>
public static class SkinCatalog
{
    public static readonly IReadOnlyList<SkinDescriptor> All = new[]
    {
        // 名称 / 文案键 / 色板 / 标题栏(浅,深) / 数值强调(浅,深) / MDIX 主次色
        new SkinDescriptor("Purple", "Settings_SkinPurple",
            "#673AB7", "#EDE7F6", "#311B92", "#512DA8", "#B39DDB",
            PrimaryColor.DeepPurple, SecondaryColor.Purple),
        new SkinDescriptor("Ocean", "Settings_SkinOcean",
            "#03A9F4", "#E1F5FE", "#01579B", "#0277BD", "#81D4FA",
            PrimaryColor.LightBlue, SecondaryColor.Cyan),
        new SkinDescriptor("Forest", "Settings_SkinForest",
            "#4CAF50", "#E8F5E9", "#1B5E20", "#2E7D32", "#A5D6A7",
            PrimaryColor.Green, SecondaryColor.LightGreen),
        new SkinDescriptor("Sunset", "Settings_SkinSunset",
            "#FF9800", "#FFF3E0", "#BF360C", "#E65100", "#FFCC80",
            PrimaryColor.Orange, SecondaryColor.Amber),
    };

    public static SkinDescriptor Get(string? name)
        => All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
           ?? All[0];
}
