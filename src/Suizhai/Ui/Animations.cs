using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Suizhai.Ui;

/// <summary>
/// 克制的过渡动画。Windows"显示动画"关闭（或远程桌面等没有硬件加速）时一律不播放，直接到结果。
/// </summary>
internal static class Animations
{
    public static bool Enabled => SystemParameters.ClientAreaAnimation && RenderCapability.Tier > 0;

    static Duration Ms(double ms) => new(TimeSpan.FromMilliseconds(ms));

    /// <summary>淡入（面板切换）。</summary>
    public static void FadeIn(UIElement element, double ms = 120)
    {
        if (!Enabled) { element.BeginAnimation(UIElement.OpacityProperty, null); element.Opacity = 1; return; }
        element.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, Ms(ms)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>从下方滑入并淡入（提示条）。</summary>
    public static void SlideUpIn(FrameworkElement element, double distance = 12, double ms = 160)
    {
        if (!Enabled) { element.Opacity = 1; return; }
        var move = new TranslateTransform(0, distance);
        element.RenderTransform = move;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(distance, 0, Ms(ms)) { EasingFunction = ease });
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Ms(ms)) { EasingFunction = ease });
    }

    /// <summary>轻轻放大再回来（点亮星标）。</summary>
    public static void Pop(FrameworkElement element, double scale = 1.25, double ms = 220)
    {
        if (!Enabled) return;
        var transform = new ScaleTransform(1, 1);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = transform;
        var animation = new DoubleAnimation(1, scale, Ms(ms / 2)) { AutoReverse = true, EasingFunction = new QuadraticEase() };
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }
}
