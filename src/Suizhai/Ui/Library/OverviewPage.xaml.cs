using System.Windows.Controls;
using Suizhai.Library;

namespace Suizhai.Ui;

/// <summary>概览工作台。连接摘录日历点击与悬停实时提示。</summary>
public partial class OverviewPage : UserControl
{
    public OverviewPage()
    {
        InitializeComponent();
        Calendar.DayClicked += day => (DataContext as OverviewViewModel)?.OpenDay(day);
        Calendar.TipProvider = day => (DataContext as OverviewViewModel)?.DayTip(day) ?? "";
        Calendar.DayHovered += day =>
        {
            CalendarHoverText.Text = day is { } d && DataContext is OverviewViewModel vm
                ? vm.DayTip(d)
                : "悬停查看当日 · 点击筛选";
        };
    }

    public void FocusSearch() { }
}
