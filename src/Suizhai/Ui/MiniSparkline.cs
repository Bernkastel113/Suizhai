using System.Windows;
using System.Windows.Media;

namespace Suizhai.Ui;

/// <summary>
/// 轻量迷你趋势图（折线 Line 或 7 日柱状 Bars），用于概览 KPI 卡片一眼呈现近期摘录节奏。
/// </summary>
public sealed class MiniSparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<int>), typeof(MiniSparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(string), typeof(MiniSparkline),
        new FrameworkPropertyMetadata("Line", FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<int>? Values
    {
        get => (IReadOnlyList<int>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    /// <summary>"Line" 或 "Bars"。</summary>
    public string Mode
    {
        get => (string)GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    public MiniSparkline()
    {
        Loaded += (_, _) => ThemeService.Changed += InvalidateVisual;
        Unloaded += (_, _) => ThemeService.Changed -= InvalidateVisual;
    }

    Brush Res(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    protected override void OnRender(DrawingContext dc)
    {
        var values = Values;
        if (values is null || values.Count == 0 || ActualWidth < 12 || ActualHeight < 8) return;

        var brand = Res("BrandBrush", Brushes.SeaGreen);
        var soft = Res("BrandSoftBrush", Brushes.LightGreen);
        var max = Math.Max(1, values.Max());
        var w = ActualWidth;
        var h = ActualHeight;

        if (string.Equals(Mode, "Bars", StringComparison.OrdinalIgnoreCase))
        {
            var count = values.Count;
            var gap = 3.0;
            var barW = Math.Max(3.0, (w - gap * (count - 1)) / count);
            for (var i = 0; i < count; i++)
            {
                var ratio = values[i] / (double)max;
                var barH = Math.Max(3.0, ratio * (h - 2));
                var x = i * (barW + gap);
                var y = h - barH;
                var brush = i >= count - 2 && values[i] > 0 ? brand : soft;
                dc.DrawRoundedRectangle(brush, null, new Rect(x, y, barW, barH), 2, 2);
            }
            return;
        }

        if (values.Count == 1) return;
        var min = values.Min();
        var span = Math.Max(1, max - min);
        var padY = 3.0;
        var stepX = (w - 4) / (values.Count - 1);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (var i = 0; i < values.Count; i++)
            {
                var x = 2 + i * stepX;
                var norm = max == min ? 0.5 : (values[i] - min) / (double)span;
                var y = h - padY - norm * (h - padY * 2);
                var pt = new Point(x, y);
                if (i == 0) ctx.BeginFigure(pt, isFilled: false, isClosed: false);
                else ctx.LineTo(pt, isStroked: true, isSmoothJoin: true);
            }
        }
        geo.Freeze();
        var pen = new Pen(brand, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.DrawGeometry(null, pen, geo);
    }
}
