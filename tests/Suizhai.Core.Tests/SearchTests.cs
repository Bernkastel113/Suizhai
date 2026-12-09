namespace Suizhai.Core.Tests;

public class SearchTests
{
    [Fact]
    public void Two_character_chinese_word_is_found()
    {
        using var t = new TestDb();
        var a = t.Add("Redis 缓存击穿的处理办法");
        t.Add("和这个无关的内容");
        Assert.Equal([a], t.Search("缓存"));
    }

    [Fact]
    public void Single_character_is_found()
    {
        using var t = new TestDb();
        var a = t.Add("猫");
        t.Add("狗");
        Assert.Equal([a], t.Search("猫"));
    }

    [Fact]
    public void Long_chinese_phrase_uses_fts()
    {
        using var t = new TestDb();
        var a = t.Add("分布式系统中的一致性问题");
        t.Add("一致的看法");
        Assert.Equal([a], t.Search("一致性"));
    }

    [Fact]
    public void Mixed_chinese_and_english_is_case_insensitive()
    {
        using var t = new TestDb();
        var a = t.Add("使用 SQLite 的 FTS5 扩展");
        Assert.Equal([a], t.Search("sqlite"));
        Assert.Equal([a], t.Search("fts5 扩展"));
        Assert.Empty(t.Search("fts5 不存在"));
    }

    [Fact]
    public void Note_tags_and_source_title_are_searched()
    {
        using var t = new TestDb();
        var byNote = t.Add("正文一", note: "这是备注里的关键字");
        var byTag = t.Add("正文二", tags: "面试 算法");
        var byTitle = t.Add("正文三", title: "深入理解计算机系统");
        Assert.Equal([byNote], t.Search("关键字"));
        Assert.Equal([byTag], t.Search("面试"));
        Assert.Equal([byTag], t.Search("算法"));
        Assert.Equal([byTitle], t.Search("计算机系统"));
    }

    [Fact]
    public void Like_special_characters_are_literal()
    {
        using var t = new TestDb();
        var a = t.Add("100% 正确");
        t.Add("100 分");
        Assert.Equal([a], t.Search("0%"));
        Assert.Empty(t.Search("_"));
    }

    [Fact]
    public void Fts_syntax_characters_do_not_break_query()
    {
        using var t = new TestDb();
        var a = t.Add("he said \"hello\" AND bye");
        Assert.Equal([a], t.Search("\"hello\""));
        Assert.Empty(t.Search("NEAR(x"));
        Assert.Empty(t.Search("***"));
    }

    [Fact]
    public void Category_filter_combines_with_search()
    {
        using var t = new TestDb();
        var cat = t.Categories.Create("工作");
        var a = t.Add("项目缓存设计", category: cat);
        t.Add("个人缓存笔记");
        Assert.Equal([a], t.Search("缓存", cat));
        Assert.Equal(2, t.Search("缓存").Count);
    }

    [Fact]
    public void Results_are_newest_first()
    {
        using var t = new TestDb();
        var a = t.Add("第一条");
        Thread.Sleep(5);
        var b = t.Add("第二条");
        Assert.Equal([b, a], t.Search(""));
    }
}
