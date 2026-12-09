using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Suizhai.Core;
using Suizhai.Core.Markup;
using Suizhai.Core.Review;

namespace Suizhai.Library;

/// <summary>"今日回顾"里的一张卡片。</summary>
public sealed record OverviewPick(long Id, string Label, string Text, string Meta);

/// <summary>"一些数字"里的一项。</summary>
public sealed record OverviewStat(string Value, string Label);

/// <summary>带占比淡底条的来源行。</summary>
public sealed record OverviewSourceBar(SourceCard Card, string Title, string CountText, double Ratio);

/// <summary>带占比淡底条的标签行。</summary>
public sealed record OverviewTagBar(TagCount Tag, string Label, string CountText, double Ratio);

/// <summary>
/// 概览首页：今日回顾（随机几条旧摘录）、间隔回顾的待复习数量、摘录日历（最近一年每天存了多少条）、
/// 最近在读的来源、一些数字和常用标签。每次切到概览、数据变动时刷新。
/// </summary>
public sealed partial class OverviewViewModel : ObservableObject
{
    const int PickCount = 3;
    const int RecentSourceCount = 5;

    readonly LibraryViewModel _owner;
    int _pickOffset;

    internal OverviewViewModel(LibraryViewModel owner) => _owner = owner;

    AppServices Services => _owner.Services;

    [ObservableProperty] string _dateText = "";
    [ObservableProperty] string _greeting = "";

    [ObservableProperty] IReadOnlyList<OverviewPick> _picks = [];
    [ObservableProperty] bool _picksVisible;
    [ObservableProperty] bool _canNextPicks;
    [ObservableProperty] string _picksEmpty = "";
    [ObservableProperty] string _sourceBarsTitle = "高频来源占比";

    [ObservableProperty] int _dueCount;
    [ObservableProperty] string _reviewTitle = "";
    [ObservableProperty] string _reviewHint = "";
    [ObservableProperty] bool _canStartReview;
    [ObservableProperty] double _reviewProgress;
    [ObservableProperty] string _reviewProgressText = "0%";
    [ObservableProperty] string _reviewRatioBadge = "";

    [ObservableProperty] string _totalCountText = "0";
    [ObservableProperty] string _weekAddedText = "+0";
    [ObservableProperty] string _bilingualCountText = "0";
    [ObservableProperty] string _bilingualShareText = "0%";
    [ObservableProperty] string _activeSourcesText = "0";
    [ObservableProperty] string _topSourceHint = "";
    [ObservableProperty] IReadOnlyList<int> _weekDailyCounts = [];
    [ObservableProperty] IReadOnlyList<int> _cumulativeTrend = [];

    /// <summary>最近一年每天（本地日期）的摘录数，日历控件按它画格子。</summary>
    [ObservableProperty] IReadOnlyDictionary<DateTime, int> _calendar = new Dictionary<DateTime, int>();
    [ObservableProperty] DateTime _calendarEnd = DateTime.Today;
    [ObservableProperty] string _calendarSummary = "";

    [ObservableProperty] IReadOnlyList<SourceCard> _recentSources = [];
    [ObservableProperty] IReadOnlyList<OverviewSourceBar> _sourceBars = [];
    [ObservableProperty] IReadOnlyList<OverviewStat> _stats = [];
    [ObservableProperty] IReadOnlyList<TagCount> _topTags = [];
    [ObservableProperty] IReadOnlyList<OverviewTagBar> _tagBars = [];

    /// <summary>库里一条摘录都没有：只显示欢迎和入门提示。</summary>
    [ObservableProperty] bool _isEmpty;

    public void Refresh()
    {
        var today = DateTime.Today;
        var now = DateTime.Now;
        DateText = today.ToString("M月d日 dddd", CultureInfo.GetCultureInfo("zh-CN"));
        Greeting = now.Hour switch { < 5 => "夜深了", < 11 => "早上好", < 13 => "中午好", < 18 => "下午好", _ => "晚上好" };

        var total = Services.Categories.TotalCount();
        IsEmpty = total == 0;

        RefreshPicks(today);
        RefreshReview(today);

        // 摘录日历：最近 53 周（日历控件按周排，从 52 周前那一周的周一开始）
        var start = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)).AddDays(-52 * 7);
        var counts = Services.Excerpts.DailyCounts(start.ToUniversalTime());
        Calendar = counts;
        CalendarEnd = today;
        var yearAgo = today.AddDays(-364);
        var yearCounts = counts.Where(kv => kv.Key >= yearAgo).ToList();
        var streak = 0;
        // 连续摘录：今天还没存的话从昨天往前数
        for (var d = counts.ContainsKey(today) ? today : today.AddDays(-1); counts.ContainsKey(d); d = d.AddDays(-1)) streak++;
        CalendarSummary = yearCounts.Count == 0 ? "最近一年还没有摘录"
            : $"最近一年存了 {yearCounts.Sum(kv => kv.Value):N0} 条，有 {yearCounts.Count} 天在摘录" + (streak >= 2 ? $"，已经连续 {streak} 天" : "");

        var allSources = Services.Excerpts.SourceGroups(minCount: 1);
        var sourceByKey = allSources.ToDictionary(s => s.Key, StringComparer.Ordinal);
        RecentSources = Services.Excerpts.SourceGroupsSince(today.AddDays(-6).ToUniversalTime(), RecentSourceCount)
            .Select(s => new SourceCard { Source = sourceByKey.TryGetValue(s.Key, out var full) ? full : s, RecentCount = s.Count }).ToList();

        var weekDays = Enumerable.Range(0, 7).Select(i => counts.GetValueOrDefault(today.AddDays(-(6 - i)))).ToList();
        WeekDailyCounts = weekDays;
        var weekTotal = weekDays.Sum();
        var running = Math.Max(0, total - weekTotal);
        var trend = new List<int>(7);
        foreach (var dayCount in weekDays)
        {
            running += dayCount;
            trend.Add(running);
        }
        CumulativeTrend = trend;

        // 占比口径与标题保持一致：近 7 日活跃来源按近 7 日总量算占比，回退全部来源按历史总量算占比
        var usingRecent = RecentSources.Count > 0;
        SourceBarsTitle = usingRecent ? "近 7 日高频来源" : "高频来源占比";
        var displaySources = usingRecent
            ? RecentSources
            : allSources.Take(RecentSourceCount).Select(s => new SourceCard { Source = s }).ToList();
        var sourceDenom = Math.Max(1, usingRecent ? weekTotal : total);
        SourceBars = displaySources.Select(s =>
        {
            var n = usingRecent ? s.RecentCount : s.Source.Count;
            return new OverviewSourceBar(s, s.Title, $"{n} 条", Math.Clamp(n / (double)sourceDenom, 0.06, 1.0));
        }).ToList();

        var bilingual = Services.Excerpts.BilingualCount();
        TotalCountText = total.ToString("N0", CultureInfo.InvariantCulture);
        WeekAddedText = $"+{weekTotal:N0}";
        BilingualCountText = bilingual.ToString("N0", CultureInfo.InvariantCulture);
        BilingualShareText = total > 0 ? $"{Math.Round(bilingual * 100.0 / total):0}%" : "0%";
        ActiveSourcesText = allSources.Count.ToString("N0", CultureInfo.InvariantCulture);
        var leading = allSources.OrderByDescending(s => s.Count).Take(2).ToList();
        TopSourceHint = leading.Count == 0 ? "暂无来源"
            : leading[0].Count > 1 && (leading.Count == 1 || leading[0].Count > leading[1].Count) ? $"{leading[0].DisplayTitle} 为主"
            : $"分布在 {allSources.Count:N0} 处";

        var monthStart = new DateTime(today.Year, today.Month, 1);
        Stats =
        [
            new(total.ToString("N0", CultureInfo.InvariantCulture), "条摘录"),
            new(Services.Excerpts.CountSince(monthStart.ToUniversalTime()).ToString("N0", CultureInfo.InvariantCulture), "本月新增"),
            new(Services.Excerpts.StarredCount().ToString("N0", CultureInfo.InvariantCulture), "星标"),
            new(Services.Reviews.Count().ToString("N0", CultureInfo.InvariantCulture), "在回顾中"),
        ];
        var tagDenom = Math.Max(1, total);
        TopTags = Services.Excerpts.TagCounts().Take(8).ToList();
        TagBars = TopTags.Take(5).Select(t => new OverviewTagBar(t, $"#{t.Name}", $"{t.Count} 条", Math.Clamp(t.Count / (double)tagDenom, 0.06, 1.0))).ToList();
    }

    void RefreshPicks(DateTime today)
    {
        var s = Services.Settings;
        var hidden = s.ReviewHiddenDate == today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (!s.ReviewEnabled || hidden)
        {
            Picks = [];
            PicksVisible = false;
            CanNextPicks = false;
            return;
        }
        PicksVisible = true;
        var dates = Services.Excerpts.AllDates().Select(d => (d.Id, d.CreatedAt.ToLocalTime())).ToList();
        var eligibleCount = dates.Count(d => (today - d.Item2.Date).Days >= 7);
        var picks = new List<OverviewPick>();
        foreach (var pick in ReviewPicker.PickMany(dates, today, PickCount, _pickOffset))
        {
            if (Services.Excerpts.Get(pick.Id) is not { } e) continue;
            picks.Add(new OverviewPick(e.Id, pick.Label, TextUtil.Preview(LiteMarkdown.ToPlainText(e.Body), 120),
                string.Join(" · ", new[] { e.CategoryName, SourceNames.Display(e.SourceTitle, e.SourceApp, e.SourceUrl) }
                    .Where(x => !string.IsNullOrWhiteSpace(x)))));
        }
        Picks = picks;
        CanNextPicks = picks.Count > 0 && eligibleCount > PickCount;
        PicksEmpty = picks.Count > 0 ? "" : "存满一周以后，这里每天会挑几条旧摘录给你看看。";
    }

    void RefreshReview(DateTime today)
    {
        var reviews = Services.Reviews;
        var inReview = reviews.Count();
        DueCount = reviews.DueCount(today);
        CanStartReview = DueCount > 0;
        if (inReview == 0)
        {
            ReviewProgress = 0;
            ReviewProgressText = "0%";
            ReviewRatioBadge = "未开启";
            ReviewTitle = "间隔回顾";
            ReviewHint = "在摘录上点“加入回顾”（或者批量加入、按标签加入），它会按 1、3、7、15、30、60 天的间隔回到这里，帮你记住。";
        }
        else if (DueCount > 0)
        {
            var done = Math.Max(0, inReview - DueCount);
            ReviewProgress = Math.Clamp(done / (double)inReview, 0, 1);
            ReviewProgressText = $"{Math.Round(ReviewProgress * 100):0}%";
            ReviewRatioBadge = $"{done} / {inReview}";
            ReviewTitle = $"今天有 {DueCount} 条要复习";
            ReviewHint = $"共 {inReview} 条在回顾中，先看来源与备注回想，再按空格揭晓正文。";
        }
        else
        {
            ReviewProgress = 1;
            ReviewProgressText = "100%";
            ReviewRatioBadge = $"{inReview} / {inReview}";
            ReviewTitle = "今天的复习做完了";
            var next = reviews.NextDueAfter(today);
            ReviewHint = $"回顾里一共 {inReview} 条" + (next is { } d ? $"，下一批在{SpacedReview.Describe((int)(d - today).TotalDays)}。" : "。");
        }
    }

    [RelayCommand]
    void NextPicks()
    {
        _pickOffset += PickCount;
        RefreshPicks(DateTime.Today);
    }

    [RelayCommand]
    void HidePicks()
    {
        Services.Settings.ReviewHiddenDate = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _owner.Ui.SaveSettings();
        RefreshPicks(DateTime.Today);
    }

    [RelayCommand]
    void OpenPick(OverviewPick? pick)
    {
        if (pick is not null) _owner.ShowExcerpt(pick.Id, "");
    }

    [RelayCommand]
    void StartReview() => _owner.StartReview();

    [RelayCommand]
    void OpenSource(SourceCard? card)
    {
        if (card is not null) _owner.OpenSourceCard(card);
    }

    [RelayCommand]
    void OpenTag(TagCount? tag)
    {
        if (tag is not null) _owner.OpenTag(tag.Name);
    }

    /// <summary>点了日历里的某一天：在"全部"里列出那天保存的摘录。</summary>
    public void OpenDay(DateTime day) => _owner.ShowDay(day);

    /// <summary>日历格子的提示文字。</summary>
    public string DayTip(DateTime day)
    {
        var n = Calendar.GetValueOrDefault(day);
        var text = day.ToString(day.Year == DateTime.Today.Year ? "M月d日 dddd" : "yyyy年M月d日", CultureInfo.GetCultureInfo("zh-CN"));
        return n > 0 ? $"{text}：{n} 条" : $"{text}：没有摘录";
    }

    [RelayCommand]
    void NewMemo() => _owner.NewMemoCommand.Execute(null);

    /// <summary>概览顶部的搜索框按了回车：到"全部"里搜。</summary>
    public void Search(string text) => _owner.SearchFor(text);
}
