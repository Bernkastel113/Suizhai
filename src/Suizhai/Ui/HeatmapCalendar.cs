using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Suizhai.Ui;

/// <summary>
/// 摘录日历：最近 53 周，每天一个小方格，按当天存的条数分四档深浅（墨绿）。
/// 一列是一周（周一在上），上面标月份，左边标"一 三 五"。鼠标悬停显示日期和条数，点一下触发 <see cref="DayClicked"/>。
/// </summary>
public sealed class HeatmapCalendar : FrameworkElement
{
    const int Weeks = 53;
    const double LabelWidth = 22;
    const double TopLabel = 18;
    const double MaxStep = 15;
    const double Gap = 3;

    public static readonly DependencyProperty CountsProperty = DependencyProperty.Register(nameof(Counts),
        typeof(IReadOnlyDictionary<DateTime, int>), typeof(HeatmapCalendar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EndDateProperty = DependencyProperty.Register(nameof(EndDate),
        typeof(DateTime), typeof(HeatmapCalendar), new FrameworkPropertyMetadata(DateTime.Today, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyDictionary<DateTime, int>? Counts
    {
        get => (IReadOnlyDictionary<DateTime, int>?)GetValue(CountsProperty);
        set => SetValue(CountsProperty, value);
    }

    /// <summary>最后一天（今天）。</summary>
    public DateTime EndDate
    {
        get => (DateTime)GetValue(EndDateProperty);
        set => SetValue(EndDateProperty, value);
    }

    /// <summary>点了某一天（有没有摘录都触发）。</summary>
    public event Action<DateTime>? DayClicked;

    /// <summary>鼠标悬停到某一天（或离开时为 null），用于卡片标题栏即时展示当日摘录数。</summary>
    public event Action<DateTime?>? DayHovered;

    /// <summary>格子的提示文字，由使用方提供（例如"11月3日 星期一：5 条"）。</summary>
    public Func<DateTime, string>? TipProvider { get; set; }

    readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
    DateTime? _hover;

    public HeatmapCalendar()
    {
        Cursor = Cursors.Hand;
        ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(this, 200);
        ToolTipService.SetBetweenShowDelay(this, 0);
        _tip.Opened += (_, _) => UpdateTip();
        Loaded += (_, _) => ThemeService.Changed += InvalidateVisual;
        Unloaded += (_, _) => ThemeService.Changed -= InvalidateVisual;
    }

    /// <summary>第一列那一周的周一。</summary>
    DateTime FirstDay
    {
        get
        {
            var end = EndDate.Date;
            return end.AddDays(-(((int)end.DayOfWeek + 6) % 7)).AddDays(-(Weeks - 1) * 7);
        }
    }

    double Step => Math.Max(6, Math.Min(MaxStep, (ActualWidth - LabelWidth) / Weeks));

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? LabelWidth + Weeks * MaxStep : Math.Min(availableSize.Width, LabelWidth + Weeks * MaxStep);
        var step = Math.Max(6, Math.Min(MaxStep, (width - LabelWidth) / Weeks));
        return new Size(width, TopLabel + 7 * step);
    }

    Brush Res(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    static int Level(int n) => n switch { <= 0 => 0, 1 => 1, <= 3 => 2, <= 6 => 3, _ => 4 };

    protected override void OnRender(DrawingContext dc)
    {
        var step = Step;
        var cell = step - Gap;
        var counts = Counts;
        var end = EndDate.Date;
        var first = FirstDay;
        Brush[] levels =
        [
            Res("HeatEmptyBrush", Brushes.LightGray), Res("Heat1Brush", Brushes.LightGreen), Res("Heat2Brush", Brushes.MediumSeaGreen),
            Res("Heat3Brush", Brushes.SeaGreen), Res("Heat4Brush", Brushes.DarkGreen),
        ];
        var muted = Res("MutedBrush", Brushes.Gray);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        FormattedText Text(string s) => new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 11, muted, dpi);

        // 左边的星期
        foreach (var (row, label) in new[] { (0, "一"), (2, "三"), (4, "五") })
            dc.DrawText(Text(label), new Point(0, TopLabel + row * step + (cell - 14) / 2));

        var lastMonth = -1;
        var lastLabelRight = -100.0;
        for (var w = 0; w < Weeks; w++)
        {
            var monday = first.AddDays(w * 7);
            var x = LabelWidth + w * step;
            // 包含当月在内的每月首列标上月份；末月紧贴右缘对齐且不与上一月重叠
            var monthForCol = w == Weeks - 1 ? end.Month : monday.Month;
            if (monthForCol != lastMonth)
            {
                if (lastMonth != -1)
                {
                    var ft = Text($"{monthForCol}月");
                    var labelX = Math.Min(x, Math.Max(LabelWidth, ActualWidth - ft.Width));
                    if (labelX >= lastLabelRight + 6)
                    {
                        dc.DrawText(ft, new Point(labelX, 0));
                        lastLabelRight = labelX + ft.Width;
                    }
                }
                lastMonth = monthForCol;
            }
            for (var d = 0; d < 7; d++)
            {
                var day = monday.AddDays(d);
                if (day > end) break;
                var n = counts?.GetValueOrDefault(day) ?? 0;
                var rect = new Rect(x, TopLabel + d * step, cell, cell);
                dc.DrawRoundedRectangle(levels[Level(n)], null, rect, 2.5, 2.5);
                if (_hover == day || day == end)
                    dc.DrawRoundedRectangle(null, new Pen(day == end && _hover != day ? muted : Res("BrandBrush", Brushes.SeaGreen), 1.5),
                        new Rect(rect.X - 0.5, rect.Y - 0.5, rect.Width + 1, rect.Height + 1), 3, 3);
            }
        }
    }

    DateTime? DayAt(Point p)
    {
        var step = Step;
        if (p.X < LabelWidth || p.Y < TopLabel) return null;
        var w = (int)((p.X - LabelWidth) / step);
        var d = (int)((p.Y - TopLabel) / step);
        if (w is < 0 or >= Weeks || d is < 0 or > 6) return null;
        var day = FirstDay.AddDays(w * 7 + d);
        return day > EndDate.Date ? null : day;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var day = DayAt(e.GetPosition(this));
        if (day == _hover) return;
        _hover = day;
        _tip.IsEnabled = day is not null;
        UpdateTip();
        DayHovered?.Invoke(day);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        DayHovered?.Invoke(null);
        InvalidateVisual();
    }

    void UpdateTip()
    {
        if (_hover is { } day) _tip.Content = TipProvider?.Invoke(day) ?? day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        else _tip.IsOpen = false;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (DayAt(e.GetPosition(this)) is { } day) DayClicked?.Invoke(day);
    }

    // 透明的命中区域，空白处也能接收鼠标
    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);
}
