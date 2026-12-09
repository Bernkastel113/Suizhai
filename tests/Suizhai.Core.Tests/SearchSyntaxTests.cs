using Suizhai.Core.Search;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

/// <summary>2.0 的搜索语法：筛选条件、排除、完整短语、时间；以及子分类、排序、智能视图、v4 升级。</summary>
public class SearchSyntaxTests
{
    static List<long> Ids(TestDb t, string search, long? category = null, ExcerptSort sort = ExcerptSort.Default) =>
        t.Excerpts.Query(new ExcerptFilter { Search = search, CategoryId = category, Sort = sort }).Select(e => e.Id).ToList();

    // ---------- 解析 ----------

    [Fact]
    public void Tokenize_recognizes_filters_negation_phrases_and_chinese_colon()
    {
        var tokens = SearchSyntax.Tokenize("缓存 -广告 tag:读书 分类：技术 \"逻辑 过期\" -tag:待办 http://a.com/x");
        Assert.Collection(tokens,
            t => Assert.Equal((null, "缓存", false), (t.Key, t.Value, t.Negated)),
            t => Assert.Equal((null, "广告", true), (t.Key, t.Value, t.Negated)),
            t => Assert.Equal((FilterKey.Tag, "读书", false), (t.Key, t.Value, t.Negated)),
            t => Assert.Equal((FilterKey.In, "技术", false), (t.Key, t.Value, t.Negated)),
            t => Assert.Equal((null, "逻辑 过期", false, true), (t.Key, t.Value, t.Negated, t.Quoted)),
            t => Assert.Equal((FilterKey.Tag, "待办", true), (t.Key, t.Value, t.Negated)),
            // 不认识的前缀（http:）仍然是普通词
            t => Assert.Equal((null, "http://a.com/x"), (t.Key, t.Value)));
        Assert.Equal(["缓存", "逻辑 过期", "http://a.com/x"], SearchSyntax.HighlightTerms("缓存 -广告 tag:读书 \"逻辑 过期\" http://a.com/x"));
    }

    [Fact]
    public void Remove_and_append_edit_the_text()
    {
        var text = "缓存 tag:读书  -广告";
        var tag = SearchSyntax.Tokenize(text)[1];
        Assert.Equal("缓存 -广告", SearchSyntax.Remove(text, tag));
        Assert.Equal("缓存 is:star", SearchSyntax.Append("缓存", "is:star"));
        Assert.Equal("缓存 is:star", SearchSyntax.Append("缓存 is:star", "is:star"));
        Assert.Equal("标签：读书", SearchSyntax.Describe(tag));
    }

    [Theory]
    [InlineData("2026", "2026-01-01", "2027-01-01")]
    [InlineData("2026-03", "2026-03-01", "2026-04-01")]
    [InlineData("2026/3/15", "2026-03-15", "2026-03-16")]
    [InlineData("今天", "2026-11-06", "2026-11-07")]
    [InlineData("本周", "2026-11-02", "2026-11-09")]
    [InlineData("上月", "2026-10-01", "2026-11-01")]
    [InlineData("7天", "2026-10-31", "2026-11-07")]
    public void ParseDate_understands_periods(string value, string start, string end)
    {
        var range = SearchSyntax.ParseDate(value, new DateTime(2026, 11, 6, 15, 0, 0));
        Assert.NotNull(range);
        Assert.Equal((DateTime.Parse(start), DateTime.Parse(end)), range.Value);
    }

    [Theory]
    [InlineData("2026-13")]
    [InlineData("明天见")]
    [InlineData("0天")]
    public void ParseDate_rejects_nonsense(string value) => Assert.Null(SearchSyntax.ParseDate(value, DateTime.Now));

    // ---------- 查询 ----------

    [Fact]
    public void Filters_combine_with_text()
    {
        using var t = new TestDb();
        var tech = t.Categories.Create("技术");
        var a = t.Add("缓存击穿", category: tech, tags: "redis 面试", note: "重点");
        var b = t.Add("缓存雪崩广告", tags: "redis");
        var c = t.Add("写作方法", tags: "读书", title: "写作的方法 - 知乎");
        t.Excerpts.SetStarred(c, true);

        Assert.Equal([b, a], Ids(t, "tag:redis"));
        Assert.Equal([a], Ids(t, "tag:redis -广告"));
        Assert.Equal([a], Ids(t, "in:技术"));
        Assert.Equal([b], Ids(t, "-in:技术 tag:redis"));
        Assert.Equal([c], Ids(t, "from:知乎"));
        Assert.Equal([c], Ids(t, "is:star"));
        Assert.Equal([a], Ids(t, "has:note"));
        Assert.Equal([b, a], Ids(t, "缓存 -tag:读书"));
        // 还没写完的筛选条件不起作用
        Assert.Equal(3, Ids(t, "tag:").Count);
    }

    [Fact]
    public void Exact_phrase_and_dates()
    {
        using var t = new TestDb();
        var a = t.Add("逻辑 过期 + 异步刷新");
        var b = t.Add("过期的逻辑");
        Assert.Equal([a], Ids(t, "\"逻辑 过期\""));
        Assert.Equal([b, a], Ids(t, "逻辑 过期"));

        var today = DateTime.Now.ToString("yyyy-MM-dd");
        Assert.Equal(2, Ids(t, $"after:{today}").Count);
        Assert.Empty(Ids(t, $"before:{today}"));
        Assert.Equal(2, Ids(t, "after:今天").Count);
    }

    [Fact]
    public void From_matches_renamed_source()
    {
        using var t = new TestDb();
        var a = t.Add("一", title: "无标题 - 记事本");
        var key = t.Excerpts.SourceGroupOf(a)!.Key;
        t.Excerpts.RenameSource(key, "如何读书");
        Assert.Equal([a], Ids(t, "from:如何读书"));
    }

    // ---------- 子分类 ----------

    [Fact]
    public void Sub_categories_list_under_parent_and_parent_includes_children()
    {
        using var t = new TestDb();
        var read = t.Categories.Create("读书");
        var tech = t.Categories.Create("技术");
        var novel = t.Categories.Create("小说", parentId: read);
        var a = t.Add("父分类里的", category: read);
        var b = t.Add("子分类里的", category: novel);

        var list = t.Categories.List();
        Assert.Equal(["收件箱", "读书", "小说", "技术"], list.Select(c => c.Name));
        var parent = list.Single(c => c.Id == read);
        Assert.True(parent.HasChildren);
        Assert.Equal((1, 2), (parent.Count, parent.TotalCount));
        Assert.Equal(read, list.Single(c => c.Id == novel).ParentId);

        Assert.Equal([b, a], Ids(t, "", category: read));
        Assert.Equal([b], Ids(t, "", category: novel));
        Assert.Equal([b, a], Ids(t, "in:读书"));
        Assert.Empty(Ids(t, "", category: tech));
    }

    [Fact]
    public void Only_two_levels_and_inbox_stays_flat()
    {
        using var t = new TestDb();
        var read = t.Categories.Create("读书");
        var novel = t.Categories.Create("小说", parentId: read);
        Assert.Throws<InvalidOperationException>(() => t.Categories.Create("科幻", parentId: novel));
        Assert.Throws<InvalidOperationException>(() => t.Categories.Create("杂项", parentId: CategoryStore.InboxId));
        var other = t.Categories.Create("其他");
        // 有子分类的不能再放进别的分类
        Assert.Throws<InvalidOperationException>(() => t.Categories.Move(read, other, 0));
        Assert.Throws<InvalidOperationException>(() => t.Categories.Move(read, read, 0));
        Assert.Throws<InvalidOperationException>(() => t.Categories.Move(CategoryStore.InboxId, null, 0));
    }

    [Fact]
    public void Move_reorders_and_reparents()
    {
        using var t = new TestDb();
        var a = t.Categories.Create("甲");
        var b = t.Categories.Create("乙");
        var c = t.Categories.Create("丙");

        t.Categories.Move(c, null, 0);
        Assert.Equal(["收件箱", "丙", "甲", "乙"], t.Categories.List().Select(x => x.Name));

        t.Categories.Move(b, a, 0);
        Assert.Equal(["收件箱", "丙", "甲", "乙"], t.Categories.List().Select(x => x.Name));
        Assert.Equal(a, t.Categories.List().Single(x => x.Id == b).ParentId);

        // 移回顶层，排到最后
        t.Categories.Move(b, null, 99);
        Assert.Equal(["收件箱", "丙", "甲", "乙"], t.Categories.List().Select(x => x.Name));
        Assert.Null(t.Categories.List().Single(x => x.Id == b).ParentId);
        t.Categories.Move(b, null, 0);
        Assert.Equal(["收件箱", "乙", "丙", "甲"], t.Categories.List().Select(x => x.Name));
    }

    [Fact]
    public void Deleting_parent_promotes_children()
    {
        using var t = new TestDb();
        var read = t.Categories.Create("读书");
        var novel = t.Categories.Create("小说", parentId: read);
        var a = t.Add("小说里的", category: novel);
        var b = t.Add("读书里的", category: read);

        t.Categories.Delete(read);

        Assert.Null(t.Categories.List().Single(c => c.Id == novel).ParentId);
        Assert.Equal(novel, t.Excerpts.Get(a)!.CategoryId);
        Assert.Equal(CategoryStore.InboxId, t.Excerpts.Get(b)!.CategoryId);
    }

    // ---------- 排序 ----------

    [Fact]
    public void Sort_by_updated_and_length()
    {
        using var t = new TestDb();
        var a = t.Add("短");
        var b = t.Add("长一些的正文");
        Thread.Sleep(5);
        t.Excerpts.Update(a, "短，改过", "", CategoryStore.InboxId, [], "");

        Assert.Equal([b, a], Ids(t, "", sort: ExcerptSort.Created));
        Assert.Equal([a, b], Ids(t, "", sort: ExcerptSort.Updated));
        Assert.Equal([b, a], Ids(t, "", sort: ExcerptSort.Length));
    }

    // ---------- 智能视图 ----------

    [Fact]
    public void Saved_views_crud_and_unique_names()
    {
        using var t = new TestDb();
        var views = new SavedViewStore(t.Db);
        var id = views.Create("本月读书", "tag:读书 after:本月");
        Assert.Throws<InvalidOperationException>(() => views.Create("本月读书", "x"));
        Assert.Throws<InvalidOperationException>(() => views.Create("空的", " "));

        views.Update(id, "读书", "tag:读书");
        Assert.Equal([new SavedView(id, "读书", "tag:读书")], views.List());
        views.Delete(id);
        Assert.Empty(views.List());
    }

    // ---------- v4 升级 ----------

    [Fact]
    public void Upgrading_v3_keeps_data_and_leaves_a_backup()
    {
        using var t = new TestDb(schemaVersion: 3);
        var a = t.Add("1.9 时保存的", tags: "旧标签");
        var backups = Path.Combine(t.Dir, "backups");

        t.Db.Initialize(backupBeforeUpgrade: backups);

        Assert.Equal("1.9 时保存的", t.Excerpts.Get(a)!.Body);
        Assert.Equal(["旧标签"], t.Excerpts.Get(a)!.Tags);
        var backup = Assert.Single(Directory.GetFiles(backups, "升级前自动备份-v3-*.db"));
        Assert.Null(BackupService.Validate(backup));

        // 已经是最新版本：不再备份
        t.Db.Initialize(backupBeforeUpgrade: backups);
        Assert.Single(Directory.GetFiles(backups));
    }
}
