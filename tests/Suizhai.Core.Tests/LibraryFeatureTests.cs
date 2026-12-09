using Suizhai.Core.Review;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

public class LibraryFeatureTests
{
    // ---------- 标签浏览 ----------

    [Fact]
    public void Tag_counts_ignore_trash_and_sort_by_count()
    {
        using var t = new TestDb();
        t.Add("a", tags: "读书 好句");
        t.Add("b", tags: "读书");
        var trashed = t.Add("c", tags: "读书 待办");
        t.Excerpts.MoveToTrash(trashed);

        var counts = t.Excerpts.TagCounts();
        Assert.Equal([new TagCount("读书", 2), new TagCount("好句", 1)], counts);
    }

    [Fact]
    public void Tag_filter_combines_with_category_and_search()
    {
        using var t = new TestDb();
        var cat = t.Categories.Create("技术");
        var a = t.Add("缓存击穿", category: cat, tags: "redis");
        t.Add("缓存雪崩", tags: "redis");
        t.Add("缓存穿透", category: cat, tags: "其他");

        Ids(t, new ExcerptFilter { Tag = "redis" }).ShouldHave(2);
        Assert.Equal([a], Ids(t, new ExcerptFilter { Tag = "redis", CategoryId = cat }));
        Assert.Equal([a], Ids(t, new ExcerptFilter { Tag = "redis", Search = "击穿" }));
        Assert.Empty(Ids(t, new ExcerptFilter { Tag = "不存在" }));
    }

    // ---------- 批量整理 ----------

    [Fact]
    public void Remove_tags_undoes_only_given_tags_and_drops_unused()
    {
        using var t = new TestDb();
        var a = t.Add("甲", tags: "读书");
        var b = t.Add("乙");
        t.Excerpts.AddTagsMany([a, b], ["读书", "复习"]);

        // 撤销：a 原来就有"读书"，只去掉"复习"；b 两个都是新加的
        var n = t.Excerpts.RemoveTagsMany(new Dictionary<long, IReadOnlyList<string>> { [a] = ["复习"], [b] = ["读书", "复习"] });

        Assert.Equal(2, n);
        Assert.Equal(["读书"], t.Excerpts.Get(a)!.Tags);
        Assert.Empty(t.Excerpts.Get(b)!.Tags);
        Assert.DoesNotContain("复习", t.Excerpts.AllTags());
        Assert.Empty(t.Search("复习"));
    }

    [Fact]
    public void Batch_move_add_tags_and_trash()
    {
        using var t = new TestDb();
        var cat = t.Categories.Create("读书");
        var a = t.Add("第一条", tags: "旧");
        var b = t.Add("第二条");
        var c = t.Add("第三条");

        Assert.Equal(2, t.Excerpts.MoveMany([a, b], cat));
        Assert.Equal(cat, t.Excerpts.Get(a)!.CategoryId);
        Assert.Equal(CategoryStore.InboxId, t.Excerpts.Get(c)!.CategoryId);

        Assert.Equal(2, t.Excerpts.AddTagsMany([a, b], ["新", "旧", " "]));
        var expectedTags = new[] { "旧", "新" }.Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expectedTags, t.Excerpts.Get(a)!.Tags.Order(StringComparer.Ordinal));
        Assert.Equal(expectedTags, t.Excerpts.Get(b)!.Tags.Order(StringComparer.Ordinal));
        // 标签也进了搜索索引
        Assert.Equal(2, t.Search("新").Count);

        Assert.Equal(2, t.Excerpts.MoveToTrashMany([a, c]));
        Assert.Equal([b], Ids(t, new ExcerptFilter()));
        Assert.Equal(1, t.Excerpts.RestoreMany([a, b]));
        Assert.Equal(1, t.Excerpts.DeletePermanentlyMany([c, b]));
        Assert.Null(t.Excerpts.Get(c));
        Assert.NotNull(t.Excerpts.Get(b));
    }

    [Fact]
    public void Batch_operations_skip_trashed_items()
    {
        using var t = new TestDb();
        var cat = t.Categories.Create("读书");
        var a = t.Add("在回收站");
        t.Excerpts.MoveToTrash(a);
        Assert.Equal(0, t.Excerpts.MoveMany([a], cat));
        Assert.Equal(0, t.Excerpts.AddTagsMany([a], ["x"]));
        Assert.Empty(t.Excerpts.TagCounts());
    }

    // ---------- 回顾 ----------

    static readonly DateTime Today = new(2026, 11, 5);

    [Fact]
    public void Review_skips_recent_items()
    {
        Assert.Null(ReviewPicker.Pick([(1, Today), (2, Today.AddDays(-6))], Today));
        Assert.Equal(3, ReviewPicker.Pick([(1, Today), (3, Today.AddDays(-7).AddHours(9))], Today)!.Id);
    }

    [Fact]
    public void Review_prefers_anniversaries()
    {
        var items = new List<(long, DateTime)>
        {
            (1, Today.AddDays(-20)),
            (2, Today.AddMonths(-1).AddHours(15)),
            (3, Today.AddYears(-2).AddHours(8)),
            (4, Today.AddDays(-200)),
        };
        var first = ReviewPicker.Pick(items, Today)!;
        Assert.Equal(3, first.Id);
        Assert.Equal("2 年前的今天", first.Label);
        var second = ReviewPicker.Pick(items, Today, skip: 1)!;
        Assert.Equal(2, second.Id);
        Assert.Equal("一个月前的今天", second.Label);

        // "换一条"翻完一轮后回到开头，每条都出现一次
        var all = Enumerable.Range(0, 4).Select(i => ReviewPicker.Pick(items, Today, i)!.Id).ToHashSet();
        Assert.Equal(4, all.Count);
        Assert.Equal(3, ReviewPicker.Pick(items, Today, 4)!.Id);
    }

    [Fact]
    public void Review_is_stable_within_a_day()
    {
        var items = Enumerable.Range(1, 50).Select(i => ((long)i, Today.AddDays(-10 - i * 3))).ToList();
        var a = ReviewPicker.Pick(items, Today.AddHours(9))!;
        var b = ReviewPicker.Pick(items, Today.AddHours(21))!;
        Assert.Equal(a.Id, b.Id);
    }

    [Fact]
    public void Review_labels()
    {
        Assert.Equal("10 天前", ReviewPicker.AgeLabel(Today.AddDays(-10), Today));
        Assert.Equal("3 周前", ReviewPicker.AgeLabel(Today.AddDays(-21), Today));
        Assert.Equal("4 个月前", ReviewPicker.AgeLabel(Today.AddDays(-125), Today));
        Assert.Equal("1 年多以前", ReviewPicker.AgeLabel(Today.AddDays(-400), Today));
        Assert.Equal("半年前的今天", ReviewPicker.AnniversaryLabel(Today.AddMonths(-6), Today));
        Assert.Null(ReviewPicker.AnniversaryLabel(Today.AddDays(-33), Today));
    }

    static List<long> Ids(TestDb t, ExcerptFilter f) => t.Excerpts.Query(f).Select(e => e.Id).ToList();
}

static class AssertExtensions
{
    public static void ShouldHave<T>(this IReadOnlyCollection<T> list, int count) => Assert.Equal(count, list.Count);
}
