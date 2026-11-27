using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Media;
using MaterialDesignColors;
using MaterialDesignThemes.Wpf;

namespace EasyMovie.Client.Themes;

/// <summary>一套皮肤的完整描述。加新皮肤只需往 <see cref="SkinCatalog.All"/> 加一行，不再改设置页按钮。</summary>
public sealed record SkinDescriptor(
    string Name,
    string DisplayKey,
    string TitleBarHex,
    string SwatchHex,
    PrimaryColor Primary,
    SecondaryColor Secondary) : INotifyPropertyChanged
{
    private bool _isSelected;

    /// <summary>当前是否被选中，设置页用它画明确边框（不再靠透明度暗示）。</summary>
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

    /// <summary>按当前明暗主题派生标题栏底色与文字色。
    /// 旧实现直接读 Skin.*.xaml 的固定色：选「亮白」皮肤 + 系统深色时标题栏仍是白底，与界面脱节。
    /// 这里只做一件必要的事——深色主题下把过亮的标题栏压暗，其余保留皮肤原有观感。</summary>
    public (Color Background, Color Foreground) TitleBarColors(bool dark)
    {
        var bg = ParseHex(TitleBarHex);
        if (dark && Luminance(bg) > 0.55)
        {
            // 白底 → 深灰；保留一点原色相，避免纯黑白突兀
            bg = Color.FromRgb(
                (byte)(bg.R * 0.18),
                (byte)(bg.G * 0.18),
                (byte)(bg.B * 0.18));
        }
        var fg = Luminance(bg) > 0.55
            ? Color.FromRgb(0x1F, 0x1F, 0x1F)
            : Colors.White;
        return (bg, fg);
    }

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

/// <summary>皮肤目录：唯一数据源，设置页列表、标题栏派生、MDIX 主次色都从这里取。</summary>
public static class SkinCatalog
{
    public static readonly IReadOnlyList<SkinDescriptor> All = new[]
    {
        new SkinDescriptor("Dark",   "Settings_SkinDark",   "#1E1E2E", "#7C4DFF", PrimaryColor.DeepPurple, SecondaryColor.Purple),
        new SkinDescriptor("Ocean",  "Settings_SkinOcean",  "#0277BD", "#4FC3F7", PrimaryColor.LightBlue,  SecondaryColor.Cyan),
        new SkinDescriptor("Forest", "Settings_SkinForest", "#2E7D32", "#81C784", PrimaryColor.Green,      SecondaryColor.LightGreen),
        new SkinDescriptor("Sunset", "Settings_SkinSunset", "#E65100", "#FFB74D", PrimaryColor.Orange,     SecondaryColor.Amber),
        new SkinDescriptor("Light",  "Settings_SkinLight",  "#FFFFFF", "#7C4DFF", PrimaryColor.DeepPurple, SecondaryColor.Purple),
    };

    public static SkinDescriptor Get(string? name)
        => All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
           ?? All[0];
}
