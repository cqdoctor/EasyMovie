using System.Windows;
using System.Windows.Media;

namespace EasyMovie.Client.Themes;

/// <summary>
/// 代码里手工构造 UI 时取皮肤色。
/// XAML 直接用 <c>{DynamicResource MaterialDesign.Brush.Primary}</c> 即可跟随换肤；
/// 但像热力图统计卡那种在 code-behind 里拼渐变的情况拿不到 DynamicResource，
/// 只能在这里读一份当时的色值（返回的是快照，换肤后需重建控件才更新）。
/// </summary>
public static class SkinPalette
{
    /// <summary>主色（对应 MDIX PrimaryMid）。</summary>
    public static Color Primary => Read("Skin.PrimaryColor", Color.FromRgb(0x7C, 0x4D, 0xFF));

    /// <summary>主色浅调，用于渐变第二停点。</summary>
    public static Color PrimaryLight => Read("Skin.PrimaryLightColor", Color.FromRgb(0xB3, 0x88, 0xFF));

    /// <summary>次色（对应 MDIX SecondaryMid）。</summary>
    public static Color Secondary => Read("Skin.SecondaryColor", Color.FromRgb(0x9C, 0x27, 0xB0));

    /// <summary>主色刷子，供设置页预览色块使用；冻结后可安全跨线程读取。</summary>
    public static Brush PrimaryBrush
    {
        get
        {
            var brush = new SolidColorBrush(Primary);
            brush.Freeze();
            return brush;
        }
    }

    private static Color Read(string key, Color fallback)
        => Application.Current?.TryFindResource(key) is Color c ? c : fallback;
}
