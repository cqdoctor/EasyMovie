using System;
using System.Windows;
using System.Windows.Controls;

namespace EasyMovie.Client.Controls;

/// <summary>
/// 统一的统计卡：中性卡片背景 + 弱化 label + 主色数值。
/// 首页/统计/热力图三处共用，避免每张卡一个高饱和渐变造成的「彩虹糖」观感。
/// 颜色全部走 DynamicResource，换肤与明暗主题照常联动。
/// </summary>
public partial class StatCard : UserControl
{
    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(StatCard), new PropertyMetadata(""));

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(string), typeof(StatCard), new PropertyMetadata("0"));

    public static readonly DependencyProperty DetailProperty =
        DependencyProperty.Register(nameof(Detail), typeof(string), typeof(StatCard),
            new PropertyMetadata("", (d, _) => ((StatCard)d).UpdateDetail()));

    public static readonly DependencyProperty ValueFontSizeProperty =
        DependencyProperty.Register(nameof(ValueFontSize), typeof(double), typeof(StatCard), new PropertyMetadata(25.0));

    public static readonly DependencyProperty ProgressProperty =
        DependencyProperty.Register(nameof(Progress), typeof(double), typeof(StatCard),
            new PropertyMetadata(-1.0, OnProgressChanged));

    public static readonly DependencyProperty DetailVisibilityProperty =
        DependencyProperty.Register(nameof(DetailVisibility), typeof(Visibility), typeof(StatCard),
            new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty ProgressVisibilityProperty =
        DependencyProperty.Register(nameof(ProgressVisibility), typeof(Visibility), typeof(StatCard),
            new PropertyMetadata(Visibility.Collapsed));

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string Detail
    {
        get => (string)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    public double ValueFontSize
    {
        get => (double)GetValue(ValueFontSizeProperty);
        set => SetValue(ValueFontSizeProperty, value);
    }

    /// <summary>0-100 的百分比；小于 0 表示不显示进度条。</summary>
    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public Visibility DetailVisibility
    {
        get => (Visibility)GetValue(DetailVisibilityProperty);
        private set => SetValue(DetailVisibilityProperty, value);
    }

    public Visibility ProgressVisibility
    {
        get => (Visibility)GetValue(ProgressVisibilityProperty);
        private set => SetValue(ProgressVisibilityProperty, value);
    }

    public StatCard()
    {
        InitializeComponent();
        UpdateProgress();
    }

    /// <summary>由 code-behind 设置 0-100 的进度百分比；负数隐藏进度条。</summary>
    public void SetProgress(double percent) => Progress = percent;

    private static void OnProgressChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((StatCard)d).UpdateProgress();

    private void UpdateProgress()
    {
        var show = Progress >= 0;
        ProgressVisibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && ActualWidth > 0)
            ProgressFill.Width = TrackWidth * Progress / 100.0;
    }

    private void UpdateDetail()
        => DetailVisibility = string.IsNullOrWhiteSpace(Detail) ? Visibility.Collapsed : Visibility.Visible;

    private double TrackWidth => Math.Max(0, ActualWidth - 14 - 14); // 左右 Padding

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (Progress >= 0 && sizeInfo.NewSize.Width > 0)
            ProgressFill.Width = TrackWidth * Progress / 100.0;
    }
}
