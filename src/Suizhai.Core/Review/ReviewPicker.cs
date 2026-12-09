namespace Suizhai.Core.Review;

public sealed record ReviewPick(long Id, string Label);

/// <summary>
/// 挑一条旧摘录给用户回顾。
/// 先挑"整一个月 / 三个月 / 半年 / 一年……前的今天"保存的，再从其余超过一周的摘录里随机挑。
/// 随机顺序以日期为种子：同一天里每次打开看到的是同一条，"换一条"按顺序往后翻。
/// </summary>
public static class ReviewPicker
{
    /// <summary>保存不满这么多天的摘录不参与回顾（刚存的还记得）。</summary>
    public const int MinAgeDays = 7;

    static readonly (int Months, string Label)[] Anniversaries =
    [
        (1, "一个月前的今天"), (3, "三个月前的今天"), (6, "半年前的今天"),
    ];

    /// <param name="items">未删除摘录的 id 和保存时间（本地时间）。</param>
    /// <param name="today">今天（本地日期）。</param>
    /// <param name="skip">"换一条"按了几次。</param>
    public static ReviewPick? Pick(IReadOnlyList<(long Id, DateTime CreatedLocal)> items, DateTime today, int skip = 0)
    {
        var ordered = Ordered(items, today);
        return ordered.Count == 0 ? null : ordered[((skip % ordered.Count) + ordered.Count) % ordered.Count];
    }

    /// <summary>一次挑几条（概览里的"今日回顾"）：从第 offset 条开始按顺序取 count 条，不够时绕回开头，不重复。</summary>
    public static IReadOnlyList<ReviewPick> PickMany(IReadOnlyList<(long Id, DateTime CreatedLocal)> items, DateTime today, int count, int offset = 0)
    {
        var ordered = Ordered(items, today);
        if (ordered.Count == 0) return [];
        var start = ((offset % ordered.Count) + ordered.Count) % ordered.Count;
        return Enumerable.Range(0, Math.Min(count, ordered.Count)).Select(i => ordered[(start + i) % ordered.Count]).ToList();
    }

    static List<ReviewPick> Ordered(IReadOnlyList<(long Id, DateTime CreatedLocal)> items, DateTime today)
    {
        today = today.Date;
        var candidates = items.Where(i => (today - i.CreatedLocal.Date).TotalDays >= MinAgeDays).ToList();
        if (candidates.Count == 0) return [];

        var ordered = new List<ReviewPick>();
        var used = new HashSet<long>();
        foreach (var item in candidates.OrderBy(i => i.CreatedLocal))
        {
            if (AnniversaryLabel(item.CreatedLocal.Date, today) is { } label && used.Add(item.Id))
                ordered.Add(new ReviewPick(item.Id, label));
        }

        var random = new Random(today.Year * 10000 + today.Month * 100 + today.Day);
        var rest = candidates.Where(i => !used.Contains(i.Id)).OrderBy(i => i.Id).ToList();
        // Fisher–Yates：对同一组数据、同一天，结果固定
        for (var i = rest.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (rest[i], rest[j]) = (rest[j], rest[i]);
        }
        ordered.AddRange(rest.Select(i => new ReviewPick(i.Id, AgeLabel(i.CreatedLocal.Date, today))));
        return ordered;
    }

    /// <summary>整月数或整年数之前的同一天返回说明文字，否则 null。月底日期按 AddMonths 的规则（例如 3 月 31 日的一个月前是 2 月 28/29 日）。</summary>
    public static string? AnniversaryLabel(DateTime created, DateTime today)
    {
        foreach (var (months, label) in Anniversaries)
            if (today.AddMonths(-months) == created) return label;
        for (var years = 1; years <= 50; years++)
        {
            var past = today.AddYears(-years);
            if (past < created) break;
            if (past == created) return years == 1 ? "一年前的今天" : $"{years} 年前的今天";
        }
        return null;
    }

    public static string AgeLabel(DateTime created, DateTime today)
    {
        var days = (int)(today - created).TotalDays;
        if (days < 14) return $"{days} 天前";
        if (days < 60) return $"{days / 7} 周前";
        if (days < 365) return $"{days / 30} 个月前";
        return $"{days / 365} 年多以前";
    }
}
