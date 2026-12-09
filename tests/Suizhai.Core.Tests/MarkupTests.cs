using Suizhai.Core.Markup;

namespace Suizhai.Core.Tests;

public class MarkupTests
{
    static string Dump(IReadOnlyList<MdInline> inlines) => string.Concat(inlines.Select(i => i.Kind switch
    {
        MdInlineKind.Text => i.Text,
        MdInlineKind.Bold => "<b>" + Dump(i.Children!) + "</b>",
        MdInlineKind.Highlight => "<m>" + Dump(i.Children!) + "</m>",
        MdInlineKind.Italic => "<i>" + Dump(i.Children!) + "</i>",
        MdInlineKind.Code => "<c>" + i.Text + "</c>",
        MdInlineKind.Link => $"<a {i.Target}>" + Dump(i.Children!) + "</a>",
        MdInlineKind.Ref => "<r>" + i.Text + "</r>",
        _ => "?",
    }));

    static string Inline(string text) => Dump(LiteMarkdown.ParseInline(text));

    [Theory]
    [InlineData("这是**重点**内容", "这是<b>重点</b>内容")]
    [InlineData("要==记住==的", "要<m>记住</m>的")]
    [InlineData("**加粗里有==高亮==**", "<b>加粗里有<m>高亮</m></b>")]
    [InlineData("用 `git log` 看", "用 <c>git log</c> 看")]
    [InlineData("看[这里](https://example.com/a)吧", "看<a https://example.com/a>这里</a>吧")]
    [InlineData("参考 https://example.com/x?a=1。后面", "参考 <a https://example.com/x?a=1>https://example.com/x?a=1</a>。后面")]
    [InlineData("见 [[#12]] 那条", "见 <r>#12</r> 那条")]
    [InlineData("没闭合的**标记", "没闭合的**标记")]
    [InlineData("a == b 不是高亮 == c", "a == b 不是高亮 == c")]
    [InlineData(@"转义 \*\*不加粗\*\*", "转义 **不加粗**")]
    [InlineData("[坏链接](javascript:alert(1))", "[坏链接](javascript:alert(1))")]
    [InlineData("***三个星***", "<b><i>三个星</i></b>")]
    public void Parses_inline_subset(string text, string expected) => Assert.Equal(expected, Inline(text));

    [Fact]
    public void Parses_blocks_keeping_single_newlines()
    {
        var blocks = LiteMarkdown.Parse("第一行\n第二行\n\n> 引用一\n> 引用二\n- 项目一\n- 项目二\n3. 第三\n普通");
        Assert.Equal(
            [MdBlockKind.Paragraph, MdBlockKind.Quote, MdBlockKind.Bullet, MdBlockKind.Bullet, MdBlockKind.Ordered, MdBlockKind.Paragraph],
            blocks.Select(b => b.Kind));
        Assert.Equal(2, blocks[0].Lines.Count);
        Assert.Equal(2, blocks[1].Lines.Count);
        Assert.Equal(3, blocks[4].Number);
        Assert.Equal("项目一", Dump(blocks[2].Lines[0]));
    }

    [Fact]
    public void Bold_at_line_start_is_not_a_list()
    {
        var blocks = LiteMarkdown.Parse("**重点** 开头");
        Assert.Equal(MdBlockKind.Paragraph, blocks.Single().Kind);
    }

    [Fact]
    public void Plain_text_strips_markers()
    {
        Assert.Equal("这是重点内容", LiteMarkdown.ToPlainText("这是**重点**内容"));
        Assert.Equal("引用\n\n· 一\n· 二", LiteMarkdown.ToPlainText("> 引用\n- 一\n- 二"));
        Assert.Equal("没有标记的文字", LiteMarkdown.ToPlainText("没有标记的文字"));
        Assert.Equal("看这里", LiteMarkdown.ToPlainText("看[这里](https://example.com)"));
    }

    [Fact]
    public void Toggle_wraps_and_unwraps()
    {
        // 选中"重点"加粗
        var (t1, s1, l1) = LiteMarkdown.ToggleWrap("这是重点内容", 2, 2, "**");
        Assert.Equal("这是**重点**内容", t1);
        Assert.Equal("重点", t1.Substring(s1, l1));
        // 再按一次去掉（选择在标记里面）
        var (t2, s2, l2) = LiteMarkdown.ToggleWrap(t1, s1, l1, "**");
        Assert.Equal("这是重点内容", t2);
        Assert.Equal("重点", t2.Substring(s2, l2));
        // 选中的文字带着标记
        Assert.Equal("这是重点内容", LiteMarkdown.ToggleWrap("这是==重点==内容", 2, 6, "==").Text);
        // 没选中：插入一对，光标在中间；再按一次删掉
        var (t3, s3, _) = LiteMarkdown.ToggleWrap("ab", 1, 0, "==");
        Assert.Equal("a====b", t3);
        Assert.Equal(3, s3);
        Assert.Equal("ab", LiteMarkdown.ToggleWrap(t3, s3, 0, "==").Text);
    }

    [Fact]
    public void Toggle_wraps_each_line_and_trims_spaces()
    {
        Assert.Equal("**一**\n\n**二**", LiteMarkdown.ToggleWrap("一\n\n二", 0, 4, "**").Text);
        var (text, start, length) = LiteMarkdown.ToggleWrap("前 词 后", 1, 3, "**");
        Assert.Equal("前 **词** 后", text);
        Assert.Equal("词", text.Substring(start, length));
    }
}
