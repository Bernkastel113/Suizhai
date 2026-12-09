using Suizhai.Core.Export;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

public class StarTests
{
    [Fact]
    public void Star_and_unstar_without_touching_updated_time()
    {
        using var t = new TestDb();
        var a = t.Add("第一条");
        var before = t.Excerpts.Get(a)!;
        Assert.False(before.IsStarred);

        t.Excerpts.SetStarred(a, true);
        var starred = t.Excerpts.Get(a)!;
        Assert.True(starred.IsStarred);
        Assert.Equal(before.UpdatedAt, starred.UpdatedAt);

        // 再加一次不改变加星标的时间
        t.Excerpts.SetStarred(a, true);
        Assert.Equal(starred.StarredAt, t.Excerpts.Get(a)!.StarredAt);

        t.Excerpts.SetStarred(a, false);
        Assert.False(t.Excerpts.Get(a)!.IsStarred);
    }

    [Fact]
    public void Starred_filter_count_and_trash()
    {
        using var t = new TestDb();
        var a = t.Add("苹果");
        var b = t.Add("香蕉");
        t.Add("橙子");
        Assert.Equal(2, t.Excerpts.SetStarredMany([a, b], true));
        Assert.Equal(0, t.Excerpts.SetStarredMany([a], true));

        Assert.Equal(2, t.Excerpts.StarredCount());
        Assert.Equal([b, a], t.Excerpts.Query(new ExcerptFilter { Starred = true }).Select(e => e.Id));
        Assert.Equal([a], t.Excerpts.Query(new ExcerptFilter { Starred = true, Search = "苹果" }).Select(e => e.Id));
        Assert.True(t.Excerpts.Query(new ExcerptFilter { Search = "苹果" })[0].Starred);

        // 进回收站后不算在星标里，恢复后星标还在
        t.Excerpts.MoveToTrash(a);
        Assert.Equal(1, t.Excerpts.StarredCount());
        Assert.Equal([b], t.Excerpts.Query(new ExcerptFilter { Starred = true }).Select(e => e.Id));
        t.Excerpts.Restore(a);
        Assert.Equal(2, t.Excerpts.StarredCount());
    }

    [Fact]
    public void Starred_view_orders_by_star_time()
    {
        using var t = new TestDb();
        var older = t.Add("先保存");
        var newer = t.Add("后保存");
        t.Excerpts.SetStarred(newer, true);
        Thread.Sleep(5);
        t.Excerpts.SetStarred(older, true);
        Assert.Equal([older, newer], t.Excerpts.Query(new ExcerptFilter { Starred = true }).Select(e => e.Id));
    }

    [Fact]
    public void Starred_first_puts_stars_on_top()
    {
        using var t = new TestDb();
        var a = t.Add("缓存一");
        var b = t.Add("缓存二");
        var c = t.Add("缓存三");
        t.Excerpts.SetStarred(a, true);

        Assert.Equal([a, c, b], t.Excerpts.Query(new ExcerptFilter { Search = "缓存", StarredFirst = true }).Select(e => e.Id));
        Assert.Equal([a, c], t.Excerpts.Query(new ExcerptFilter { StarredFirst = true, Limit = 2 }).Select(e => e.Id));
        Assert.Equal([c, b, a], t.Excerpts.Query(new ExcerptFilter { Search = "缓存" }).Select(e => e.Id));
    }

    [Fact]
    public void Markdown_marks_starred()
    {
        using var t = new TestDb();
        var a = t.Add("好句子");
        t.Excerpts.SetStarred(a, true);
        Assert.Contains("- 星标：★", MarkdownExporter.FormatOne(t.Excerpts.Get(a)!));
    }

    [Fact]
    public void Upgrades_v1_database_and_keeps_data()
    {
        // v1 的结构（1.6 及以前）
        using var t = new TestDb(schemaVersion: 1);
        var a = t.Add("升级前保存的");

        t.Db.Initialize();
        using (var conn = t.Db.Open()) Assert.Equal(Migrations.LatestVersion, Migrations.CurrentVersion(conn));
        Assert.Equal("升级前保存的", t.Excerpts.Get(a)!.Body);
        Assert.False(t.Excerpts.Get(a)!.IsStarred);
        t.Excerpts.SetStarred(a, true);
        Assert.True(t.Excerpts.Get(a)!.IsStarred);
    }
}
