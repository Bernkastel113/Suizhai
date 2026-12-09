using Suizhai.Core.Review;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

public class M3StorageTests
{
    static readonly DateTime Today = new(2026, 11, 7);

    [Fact]
    public void Interval_sequence_follows_plan()
    {
        var seq = new List<int>();
        var interval = 0;
        for (var i = 0; i < 8; i++)
        {
            interval = SpacedReview.NextInterval(interval, ReviewOutcome.Remembered);
            seq.Add(interval);
        }
        Assert.Equal([1, 3, 7, 15, 30, 60, 60, 60], seq);
        Assert.Equal(1, SpacedReview.NextInterval(30, ReviewOutcome.Again));
        Assert.Equal("明天", SpacedReview.Describe(1));
        Assert.Equal("2 个月后", SpacedReview.Describe(60));
    }

    [Fact]
    public void Review_add_due_record_and_restore()
    {
        using var t = new TestDb();
        var reviews = new ReviewStore(t.Db);
        var a = t.Add("甲");
        var b = t.Add("乙");
        Assert.Equal(2, reviews.Add([a, b], Today));
        Assert.Equal(0, reviews.Add([a], Today));   // 已经在里面
        Assert.Equal([a, b], reviews.Due(Today));

        var before = reviews.Record(a, ReviewOutcome.Remembered, Today)!;
        Assert.Equal(0, before.IntervalDays);
        var after = reviews.Get(a)!;
        Assert.Equal(1, after.IntervalDays);
        Assert.Equal(Today.AddDays(1), after.Due);
        Assert.Equal(1, after.Reviews);
        Assert.Equal([b], reviews.Due(Today));
        Assert.Equal(Today.AddDays(1), reviews.NextDueAfter(Today));

        // 撤回：恢复到复习前
        reviews.Restore([before]);
        Assert.Equal([a, b], reviews.Due(Today));

        // 不再回顾：移出
        reviews.Record(b, ReviewOutcome.Stop, Today);
        Assert.False(reviews.Contains(b));
        Assert.Equal(1, reviews.Count());
    }

    [Fact]
    public void Trashed_excerpts_are_not_due_and_purge_removes_plan()
    {
        using var t = new TestDb();
        var reviews = new ReviewStore(t.Db);
        var a = t.Add("甲");
        reviews.Add([a], Today);
        t.Excerpts.MoveToTrash(a);
        Assert.Empty(reviews.Due(Today));
        Assert.Equal(0, reviews.Count());
        t.Excerpts.Restore(a);
        Assert.Single(reviews.Due(Today));
        t.Excerpts.MoveToTrash(a);
        t.Excerpts.DeletePermanently(a);
        Assert.Null(reviews.Get(a));
    }

    [Fact]
    public void Review_search_filters()
    {
        using var t = new TestDb();
        var reviews = new ReviewStore(t.Db);
        var a = t.Add("回顾里的");
        t.Add("不在回顾里的");
        reviews.Add([a], DateTime.Today);
        Assert.Equal([a], t.Search("is:review"));
        Assert.Equal([a], t.Search("is:due"));
        Assert.Equal([a], t.Excerpts.Query(new ExcerptFilter { InReview = true }).Select(e => e.Id));
        reviews.Record(a, ReviewOutcome.Remembered, DateTime.Today);
        Assert.Empty(t.Search("is:due"));
    }

    [Fact]
    public void Color_labels_set_search_and_restore()
    {
        using var t = new TestDb();
        var a = t.Add("红的");
        var b = t.Add("蓝的");
        t.Add("没颜色");
        Assert.Equal(1, t.Excerpts.SetColorMany([a], 1));
        Assert.Equal(1, t.Excerpts.SetColorMany([b], 5));
        Assert.Equal(0, t.Excerpts.SetColorMany([b], 5));
        Assert.Equal([a], t.Search("color:红"));
        Assert.Equal([b], t.Search("颜色:blue"));
        Assert.Equal(2, t.Search("has:color").Count);
        Assert.Single(t.Search("-has:color"));
        Assert.Equal(1, t.Excerpts.Get(a)!.ColorLabel);
        Assert.Equal(5, t.Excerpts.Query(new ExcerptFilter { Search = "蓝的" }).Single().ColorLabel);
        t.Excerpts.RestoreColors(new Dictionary<long, int?> { [a] = null });
        Assert.Null(t.Excerpts.Get(a)!.ColorLabel);
        Assert.Throws<ArgumentOutOfRangeException>(() => t.Excerpts.SetColorMany([a], 6));
    }

    [Fact]
    public void Merge_combines_in_saved_order_and_undo_restores()
    {
        using var t = new TestDb();
        var a = t.Add("第一段", note: "备注一", tags: "甲");
        var b = t.Add("第二段", tags: "乙");
        var c = t.Add("第三段", note: "备注三", tags: "甲");
        t.Excerpts.SetStarred(c, true);

        var undo = t.Excerpts.Merge([c, a, b]);
        Assert.Equal(a, undo.KeptId);
        var kept = t.Excerpts.Get(a)!;
        Assert.Equal("第一段\n\n第二段\n\n第三段", kept.Body);
        Assert.Equal("备注一\n备注三", kept.Note);
        Assert.Equal(new[] { "甲", "乙" }.Order(StringComparer.Ordinal), kept.Tags.Order(StringComparer.Ordinal));
        Assert.True(kept.IsStarred);
        Assert.NotNull(t.Excerpts.Get(b)!.DeletedAt);
        Assert.NotNull(t.Excerpts.Get(c)!.DeletedAt);
        Assert.Equal([a], t.Search("第三段"));

        t.Excerpts.UndoMerge(undo);
        kept = t.Excerpts.Get(a)!;
        Assert.Equal("第一段", kept.Body);
        Assert.Equal("备注一", kept.Note);
        Assert.False(kept.IsStarred);
        Assert.Null(t.Excerpts.Get(b)!.DeletedAt);
        Assert.Equal([c], t.Search("第三段"));
        Assert.Throws<InvalidOperationException>(() => t.Excerpts.Merge([a]));
    }

    [Fact]
    public void Split_moves_selection_to_new_excerpt_and_undo_restores()
    {
        using var t = new TestDb();
        var body = "开头一段。\n\n要拆出去的一段。\n\n结尾一段。";
        var id = t.Add(body, note: "原备注", tags: "读书");
        t.Excerpts.SetColorMany([id], 3);
        var start = body.IndexOf("要拆", StringComparison.Ordinal);

        var newId = t.Excerpts.SplitOff(id, start, "要拆出去的一段。".Length);
        var rest = t.Excerpts.Get(id)!;
        var piece = t.Excerpts.Get(newId)!;
        Assert.Equal("开头一段。\n\n结尾一段。", rest.Body);
        Assert.Equal("要拆出去的一段。", piece.Body);
        Assert.Equal("", piece.Note);
        Assert.Equal(["读书"], piece.Tags);
        Assert.Equal(3, piece.ColorLabel);
        Assert.Equal(rest.SourceTitle, piece.SourceTitle);
        Assert.True(piece.CreatedAt > rest.CreatedAt);

        t.Excerpts.UndoSplit(id, body, newId);
        Assert.Equal(body, t.Excerpts.Get(id)!.Body);
        Assert.Null(t.Excerpts.Get(newId));

        Assert.Throws<InvalidOperationException>(() => t.Excerpts.SplitOff(id, 0, body.Length));
        Assert.Throws<InvalidOperationException>(() => t.Excerpts.SplitOff(id, 5, 2));   // 选中的是空白
    }

    [Fact]
    public void Purge_trash_only_removes_old_items()
    {
        using var t = new TestDb();
        var a = t.Add("回收站里的");
        var b = t.Add("还在用的");
        t.Excerpts.MoveToTrash(a);
        Assert.Equal(0, t.Excerpts.PurgeTrashOlderThan(DateTime.UtcNow.AddDays(-30)));
        Assert.Equal(1, t.Excerpts.PurgeTrashOlderThan(DateTime.UtcNow.AddMinutes(1)));
        Assert.Null(t.Excerpts.Get(a));
        Assert.NotNull(t.Excerpts.Get(b));
    }

    [Fact]
    public void Overview_statistics()
    {
        using var t = new TestDb();
        t.Add("一", title: "文章甲");
        t.Add("二", title: "文章甲");
        t.Add("三", title: "文章乙");
        var trashed = t.Add("四", title: "文章乙");
        t.Excerpts.MoveToTrash(trashed);

        var counts = t.Excerpts.DailyCounts(DateTime.UtcNow.AddDays(-1));
        Assert.Equal(3, counts[DateTime.Today]);
        Assert.Equal(3, t.Excerpts.CountSince(DateTime.UtcNow.AddDays(-1)));
        Assert.Equal(0, t.Excerpts.CountSince(DateTime.UtcNow.AddMinutes(1)));

        var recent = t.Excerpts.SourceGroupsSince(DateTime.UtcNow.AddDays(-7), 5);
        Assert.Equal(["文章甲", "文章乙"], recent.Select(s => s.Title));
        Assert.Equal([2, 1], recent.Select(s => s.Count));
    }

    [Fact]
    public void Pick_many_returns_distinct_rotating_picks()
    {
        var items = Enumerable.Range(1, 5).Select(i => ((long)i, Today.AddDays(-10 - i))).ToList();
        var first = ReviewPicker.PickMany(items, Today, 3);
        Assert.Equal(3, first.Select(p => p.Id).Distinct().Count());
        var next = ReviewPicker.PickMany(items, Today, 3, 3);
        Assert.Equal(3, next.Select(p => p.Id).Distinct().Count());
        Assert.Contains(next, p => !first.Contains(p));
        Assert.Equal(2, ReviewPicker.PickMany(items.Take(2).ToList(), Today, 3).Count);
        Assert.Empty(ReviewPicker.PickMany([(1, Today)], Today, 3));
    }

    [Fact]
    public void List_preview_hides_markup()
    {
        using var t = new TestDb();
        t.Add("这是**重点**和==高亮==");
        Assert.Equal("这是重点和高亮", t.Excerpts.Query(new ExcerptFilter()).Single().Preview);
    }
}
