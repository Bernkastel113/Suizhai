namespace Suizhai.Core.Review;

/// <summary>回顾时的选择：记住了、再看看、不再回顾。</summary>
public enum ReviewOutcome { Remembered, Again, Stop }

/// <summary>一条摘录的回顾计划。Due 是下次该复习的日期（本地日期），IntervalDays 为 0 表示刚加入、还没复习过。</summary>
public sealed record ReviewItem(long ExcerptId, DateTime Due, int IntervalDays, int Reviews, DateTime? LastReviewedAt);

/// <summary>
/// 简化的间隔重复：每次"记住了"，间隔按 1 → 3 → 7 → 15 → 30 → 60 天往后排，之后一直是 60 天；
/// "再看看"回到 1 天（明天再出现）。刚加入回顾的摘录当天就可以复习一次。
/// </summary>
public static class SpacedReview
{
    public static readonly int[] Intervals = [1, 3, 7, 15, 30, 60];

    /// <summary>下一次的间隔（天）。Stop 返回 0（由调用方移出回顾）。</summary>
    public static int NextInterval(int current, ReviewOutcome outcome) => outcome switch
    {
        ReviewOutcome.Again => 1,
        ReviewOutcome.Stop => 0,
        _ => Intervals.FirstOrDefault(i => i > current) is var next and > 0 ? next : Intervals[^1],
    };

    /// <summary>"3 天后"、"明天"这样的说明。</summary>
    public static string Describe(int days) => days switch
    {
        <= 0 => "今天",
        1 => "明天",
        _ when days % 30 == 0 => $"{days / 30} 个月后",
        _ => $"{days} 天后",
    };
}
