using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Suizhai.Ui;

/// <summary>
/// 轻量圆形回顾进度环（纯 WPF DrawingContext 矢量绘制，跟随当前主题色板）。
/// </summary>
public sealed class ReviewRingControl : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(ReviewRingControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CenterTextProperty = DependencyProperty.Register(
        nameof(CenterText), typeof(string), typeof(ReviewRingControl),
        new FrameworkPropertyMetadata("0%", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(ReviewRingControl),
        new FrameworkPropertyMetadata(6.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public string CenterText
    {
        get => (string)GetValue(CenterTextProperty);
        set => SetValue(CenterTextProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public ReviewRingControl()
    {
        Loaded += (_, _) => ThemeService.Changed += InvalidateVisual;
        Unloaded += (_, _) => ThemeService.Changed -= InvalidateVisual;
    }

    Brush Res(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size < 16) return;
        var stroke = StrokeThickness;
        var radius = (size - stroke) / 2.0;
        var center = new Point(ActualWidth / 2.0, ActualHeight / 2.0);

        var trackPen = new Pen(Res("CanvasBrush", Brushes.LightGray), stroke);
        dc.DrawEllipse(null, trackPen, center, radius, radius);

        var p = Math.Clamp(Progress, 0, 1);
        if (p > 0.001)
        {
            var brandPen = new Pen(Res("BrandBrush", Brushes.SeaGreen), stroke)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            };
            if (p >= 0.999)
            {
                dc.DrawEllipse(null, brandPen, center, radius, radius);
            }
            else
            {
                var startAngle = -Math.PI / 2.0;
                var endAngle = startAngle + p * 2.0 * Math.PI;
                var start = new Point(center.X + radius * Math.Cos(startAngle), center.Y + radius * Math.Sin(startAngle));
                var end = new Point(center.X + radius * Math.Cos(endAngle), center.Y + radius * Math.Sin(endAngle));
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(start, isFilled: false, isClosed: false);
                    ctx.ArcTo(end, new Size(radius, radius), 0, p > 0.5, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
                }
                geo.Freeze();
                dc.DrawGeometry(null, brandPen, geo);
            }
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(new FontFamily("Segoe UI Variable, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var ft = new FormattedText(CenterText ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 15, Res("InkBrush", Brushes.Black), dpi);
        dc.DrawText(ft, new Point(center.X - ft.Width / 2.0, center.Y - ft.Height / 2.0));
    }
}
