using Suizhai.Core.Export;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

public class SourceTests
{
    static long Add(TestDb t, string body, string app = "Microsoft Edge", string process = "msedge", string title = "", string url = "", string note = "", string tags = "") =>
        t.Excerpts.Add(new ExcerptDraft
        {
            Body = body,
            Note = note,
            Tags = TextUtil.ParseTags(tags),
            Source = new ExcerptSource { App = app, Process = process, Title = title, Url = url },
        });

    // ---------- 分组 ----------

    [Fact]
    public void Groups_by_url_ignoring_fragment_and_trailing_slash()
    {
        using var t = new TestDb();
        var a = Add(t, "第一段", title: "文章 - 个人 - Microsoft​ Edge", url: "https://example.com/post/1");
        var b = Add(t, "第二段", title: "文章 - 个人 - Microsoft​ Edge", url: "https://example.com/post/1/#section-2");
        Add(t, "别的文章", title: "另一篇 - Microsoft Edge", url: "https://example.com/post/2");

        var groups = t.Excerpts.SourceGroups(minCount: 2);
        var g = Assert.Single(groups);
        Assert.Equal(2, g.Count);
        Assert.Equal("文章", g.DisplayTitle);

        var ids = t.Excerpts.Query(new ExcerptFilter { Source = g.Key }).Select(e => e.Id).ToList();
        Assert.Equal([b, a], ids);
        Assert.Equal(g.Key, t.Excerpts.SourceGroupOf(a)!.Key);
    }

    [Fact]
    public void Groups_by_process_and_title_without_url_and_skips_manual()
    {
        using var t = new TestDb();
        Add(t, "一", app: "记事本", process: "notepad", title: "笔记.txt - 记事本");
        Add(t, "二", app: "记事本", process: "notepad", title: "笔记.txt - 记事本");
        Add(t, "同名但不同程序", app: "Word", process: "winword", title: "笔记.txt - 记事本");
        var manual = Add(t, "手动", app: "手动输入", process: "", title: "");
        Add(t, "手动2", app: "手动输入", process: "", title: "");

        var g = Assert.Single(t.Excerpts.SourceGroups(minCount: 2));
        Assert.Equal("笔记.txt", g.DisplayTitle);
        Assert.Equal(2, g.Count);
        Assert.Null(t.Excerpts.SourceGroupOf(manual));
        Assert.Equal(2, t.Excerpts.SourceGroups(minCount: 1).Count);
    }

    [Fact]
    public void Trash_is_excluded_and_recent_sources_come_first()
    {
        using var t = new TestDb();
        var old1 = Add(t, "旧1", title: "旧文章", url: "https://a.com/old");
        Add(t, "旧2", title: "旧文章", url: "https://a.com/old");
        Add(t, "新1", title: "新文章", url: "https://a.com/new");
        Add(t, "新2", title: "新文章", url: "https://a.com/new");

        Assert.Equal(["新文章", "旧文章"], t.Excerpts.SourceGroups().Select(g => g.Title));
        Assert.Equal(["新文章"], t.Excerpts.SourceGroups(limit: 1).Select(g => g.Title));

        t.Excerpts.MoveToTrash(old1);
        Assert.Equal(["新文章"], t.Excerpts.SourceGroups(minCount: 2).Select(g => g.Title));
        Assert.Equal(1, t.Excerpts.SourceGroupByKey(t.Excerpts.SourceGroups(minCount: 1)[1].Key)!.Count);
    }

    [Fact]
    public void Untitled_memo_under_url_keeps_page_title()
    {
        using var t = new TestDb();
        Add(t, "摘录", title: "好文章 - Google Chrome", app: "Google Chrome", url: "https://b.com/x");
        Add(t, "我的想法", app: "手动输入", process: "", title: "", url: "https://b.com/x");

        var g = Assert.Single(t.Excerpts.SourceGroups());
        Assert.Equal("好文章", g.DisplayTitle);
        Assert.Equal("Google Chrome", g.App);
    }

    // ---------- 标题整理 ----------

    [Theory]
    [InlineData("文章标题 - 个人 - Microsoft​ Edge", "Microsoft Edge", "文章标题")]
    [InlineData("文章标题 和另外 3 个页面 - 工作 - Microsoft Edge", "Microsoft Edge", "文章标题")]
    [InlineData("Some Article - Google Chrome", "Google Chrome", "Some Article")]
    [InlineData("A - B — Mozilla Firefox", "Firefox", "A - B")]
    [InlineData("论文.pdf - Adobe Acrobat Reader (64-bit)", "Adobe Acrobat Reader", "论文.pdf")]
    [InlineData("报告.docx - Word", "Microsoft Word", "报告.docx")]
    [InlineData("微信", "微信", "微信")]
    [InlineData("A - B", "记事本", "A - B")]
    public void Cleans_window_titles(string title, string app, string expected) =>
        Assert.Equal(expected, SourceNames.Clean(title, app));

    [Fact]
    public void Display_falls_back_to_host_then_app()
    {
        Assert.Equal("example.com", SourceNames.Display("", "", "https://example.com/a"));
        Assert.Equal("微信", SourceNames.Display("", "微信", ""));
    }

    // ---------- 读书笔记导出 ----------

    [Fact]
    public void Source_note_lists_excerpts_in_order_with_notes()
    {
        using var t = new TestDb();
        Add(t, "第一段\n第二行", title: "好文章 - Google Chrome", app: "Google Chrome", url: "https://b.com/x", tags: "读书");
        Add(t, "第二段", title: "好文章 - Google Chrome", app: "Google Chrome", url: "https://b.com/x", note: "值得再看", tags: "读书 方法");
        var g = Assert.Single(t.Excerpts.SourceGroups());
        var items = t.Excerpts.QueryFull(new ExcerptFilter { Source = g.Key });

        var md = MarkdownExporter.FormatSourceNote(g.DisplayTitle, items, DateTime.UtcNow).Replace("\r\n", "\n");
        Assert.StartsWith("# 好文章\n", md);
        Assert.Contains("- 链接：<https://b.com/x>", md);
        Assert.Contains("- 摘录：2 段，", md);
        Assert.Contains("- 标签：读书、方法", md);
        Assert.Contains("> 第一段\n> 第二行\n\n> 第二段\n\n**备注：**值得再看", md);
        Assert.True(md.IndexOf("第一段", StringComparison.Ordinal) < md.IndexOf("第二段", StringComparison.Ordinal));
    }

    // ---------- 带出处复制 ----------

    static Excerpt Excerpt(string body, string title = "", string app = "", string url = "") => new()
    {
        Body = body, SourceTitle = title, SourceApp = app, SourceUrl = url,
    };

    [Fact]
    public void Citation_text_style()
    {
        var nl = Environment.NewLine;
        Assert.Equal($"正文一{nl}正文二{nl}——《好文章》 https://b.com/x",
            Citation.Format(Excerpt("正文一\n正文二", "好文章 - Google Chrome", "Google Chrome", "https://b.com/x"), Citation.TextStyle));
        Assert.Equal($"正文{nl}——《笔记.txt》", Citation.Format(Excerpt("正文", "笔记.txt - 记事本", "记事本"), Citation.TextStyle));
        Assert.Equal($"正文{nl}—— https://b.com/x", Citation.Format(Excerpt("正文", url: "https://b.com/x"), Citation.TextStyle));
        Assert.Equal("手动写的", Citation.Format(Excerpt("手动写的", app: "手动输入"), Citation.TextStyle));
    }

    [Fact]
    public void Citation_markdown_style()
    {
        var nl = Environment.NewLine;
        Assert.Equal($"> 第一行{nl}>{nl}> 第三行{nl}>{nl}> —— [好文章 \\[转载\\]](https://b.com/x)",
            Citation.Format(Excerpt("第一行\n\n第三行", "好文章 [转载] - Google Chrome", "Google Chrome", "https://b.com/x"), Citation.MarkdownStyle));
        Assert.Equal($"> 正文{nl}>{nl}> —— [标题](<https://b.com/a b>)",
            Citation.Format(Excerpt("正文", "标题", "", "https://b.com/a b"), Citation.MarkdownStyle));
        Assert.Equal("> 手动写的", Citation.Format(Excerpt("手动写的", app: "手动输入"), Citation.MarkdownStyle));
    }
}
