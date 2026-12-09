using Suizhai.Core.Search;

namespace Suizhai.Core.Tests;

public class PinyinTests
{
    [Theory]
    [InlineData("读书", "ds")]
    [InlineData("收件箱", "sjx")]
    [InlineData("技术 笔记", "jsbj")]
    [InlineData("Redis 缓存", "redishc")]
    [InlineData("阿", "a")]
    [InlineData("座", "z")]
    [InlineData("新闻", "xw")]
    [InlineData("音响", "yx")]
    // 多音字只有一个读音：乐按 le
    [InlineData("音乐", "yl")]
    public void Initials_follow_pinyin(string text, string expected) => Assert.Equal(expected, Pinyin.Initials(text));

    [Fact]
    public void Punctuation_and_rare_characters_are_skipped()
    {
        Assert.Equal("ds", Pinyin.Initials("《读书》！"));
        Assert.Null(Pinyin.Initial('，'));
    }

    [Fact]
    public void Source_memory_keys_by_site_or_program()
    {
        Assert.Equal("d:zhihu.com", Storage.SourceMemoryStore.KeyFor("msedge", "https://www.zhihu.com/question/1#a"));
        Assert.Equal("d:zhuanlan.zhihu.com", Storage.SourceMemoryStore.KeyFor("chrome", "https://zhuanlan.zhihu.com/p/2"));
        Assert.Equal("p:winword", Storage.SourceMemoryStore.KeyFor("WINWORD", ""));
        Assert.Null(Storage.SourceMemoryStore.KeyFor("", ""));

        using var t = new TestDb();
        var memory = new Storage.SourceMemoryStore(t.Db);
        var cat = t.Categories.Create("技术");
        Assert.Null(memory.Recall("d:zhihu.com"));
        memory.Remember("d:zhihu.com", cat);
        Assert.Equal(cat, memory.Recall("d:zhihu.com"));
        // 分类删了，记忆一起没了
        t.Categories.Delete(cat);
        Assert.Null(memory.Recall("d:zhihu.com"));
    }

    [Fact]
    public void Fuzzy_match_prefers_prefix_then_contains_then_initials()
    {
        Assert.True(FuzzyMatch.Score("读书", "ds") > 0);
        Assert.True(FuzzyMatch.Score("读书笔记", "读书") > FuzzyMatch.Score("我的读书", "读书"));
        Assert.True(FuzzyMatch.Score("我的读书", "读书") > FuzzyMatch.Score("读书", "ds"));
        Assert.Equal(-1, FuzzyMatch.Score("技术", "ds"));
        // 几个词都要匹配
        Assert.True(FuzzyMatch.Score("移到：技术", "移到 js") > 0);
        Assert.Equal(-1, FuzzyMatch.Score("移到：技术", "移到 ds"));
        Assert.Equal(0, FuzzyMatch.Score("任何", "  "));
    }
}
