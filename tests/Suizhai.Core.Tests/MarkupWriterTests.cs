using Suizhai.Core.Markup;

namespace Suizhai.Core.Tests;

/// <summary>2.1 新增的标题、斜体、删除线，写回 Markdown，以及旧摘录的兼容处理。</summary>
public class MarkupWriterTests
{
    static string Dump(IReadOnlyList<MdInline> inlines) => string.Concat(inlines.Select(i => i.Kind switch
    {
        MdInlineKind.Text => i.Text,
        MdInlineKind.Bold => "<b>" + Dump(i.Children!) + "</b>",
        MdInlineKind.Italic => "<i>" + Dump(i.Children!) + "</i>",
        MdInlineKind.Strike => "<s>" + Dump(i.Children!) + "</s>",
        MdInlineKind.Highlight => "<m>" + Dump(i.Children!) + "</m>",
        MdInlineKind.Code => "<c>" + i.Text + "</c>",
        MdInlineKind.Link => $"<a {i.Target}>" + Dump(i.Children!) + "</a>",
        MdInlineKind.Ref => "<r>" + i.Text + "</r>",
        _ => "?",
    }));

    static string Inline(string text) => Dump(LiteMarkdown.ParseInline(text));

    static string Shape(string text) => LiteMarkdown.Describe(LiteMarkdown.Parse(text));

    [Theory]
    [InlineData("这是*斜体*内容", "这是<i>斜体</i>内容")]
    [InlineData("un*believ*able", "un<i>believ</i>able")]
    [InlineData("3*4*5", "3*4*5")]
    [InlineData("a * b * c", "a * b * c")]
    [InlineData("*斜体里有**加粗***", "<i>斜体里有<b>加粗</b></i>")]
    [InlineData("**加粗里有*斜体***", "<b>加粗里有<i>斜体</i></b>")]
    [InlineData("***都有***", "<b><i>都有</i></b>")]
    [InlineData("~~删掉~~的", "<s>删掉</s>的")]
    [InlineData("a ~~ b", "a ~~ b")]
    [InlineData("约 ~3 公里", "约 ~3 公里")]
    [InlineData(@"\*不斜体\* \~~ \#", "*不斜体* ~~ #")]
    [InlineData("没闭合的*星号", "没闭合的*星号")]
    public void Parses_new_inline_marks(string text, string expected) => Assert.Equal(expected, Inline(text));

    [Fact]
    public void Parses_headings_up_to_three_levels()
    {
        var blocks = LiteMarkdown.Parse("# 一\n正文\n## 二\n### 三\n#### 四\n#话题\n# ");
        Assert.Equal([MdBlockKind.Heading, MdBlockKind.Paragraph, MdBlockKind.Heading, MdBlockKind.Heading, MdBlockKind.Paragraph],
            blocks.Select(b => b.Kind));
        Assert.Equal([1, 2, 3], blocks.Where(b => b.Kind == MdBlockKind.Heading).Select(b => b.Number));
        // 四个井号、没有空格的、只有井号的都是普通文字
        Assert.Equal("#### 四|#话题|#", string.Join("|", blocks[4].Lines.Select(Dump)));
    }

    [Fact]
    public void Line_start_backslash_keeps_text()
    {
        var blocks = LiteMarkdown.Parse("\\- 不是列表\n\\> 不是引用\n\\1. 不是序号\n\\# 不是标题");
        Assert.Equal(MdBlockKind.Paragraph, blocks.Single().Kind);
        Assert.Equal("- 不是列表|> 不是引用|1. 不是序号|# 不是标题", string.Join("|", blocks[0].Lines.Select(Dump)));
    }

    [Fact]
    public void Blocks_remember_their_source_lines()
    {
        var blocks = LiteMarkdown.Parse("\n一\n二\n\n# 标题\n- 项\n> 引\n> 用\n");
        Assert.Equal([(1, 2), (4, 4), (5, 5), (6, 7)], blocks.Select(b => (b.FirstLine, b.LastLine)));
    }

    [Fact]
    public void Legacy_parse_ignores_new_marks()
    {
        Assert.NotEqual(LiteMarkdown.Describe(LiteMarkdown.ParseLegacy("# 标题 *斜*")), Shape("# 标题 *斜*"));
        Assert.Equal(LiteMarkdown.Describe(LiteMarkdown.ParseLegacy("**粗** ==亮== `码`")), Shape("**粗** ==亮== `码`"));
    }

    [Fact]
    public void Plain_text_strips_new_marks()
    {
        Assert.Equal("标题\n\n斜体和删除", LiteMarkdown.ToPlainText("## 标题\n*斜体*和~~删除~~"));
    }

    // ---------- 写回 ----------

    public static TheoryData<string> Samples => new()
    {
        "普通的一段文字",
        "第一行\n第二行\n\n第二段",
        "这是**重点**和==划线==，还有*斜体*与~~删除~~，`代码`",
        "# 标题\n正文\n## 小标题\n### 更小",
        "> 引用一\n> 引用二\n\n- 项目一\n- 项目二\n\n3. 第三\n4. 第四",
        "看[这里](https://example.com/a)，或者 https://example.com/b 。",
        "见 [[#12 开头几个字]] 那条",
        "* 星号列表\n+ 加号列表\n1) 括号序号\n1) 也是一",
        "算式 3*4*5 和 a == b，路径 C:\\Users\\a",
        "\\- 不是列表\n\\# 不是标题",
        "  前面有空格\n\n\n\n多个空行之后\n",
        "**没闭合 ~~也没闭合 *还是没有",
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public void Written_markdown_parses_back_the_same(string text)
    {
        var blocks = LiteMarkdown.Parse(text);
        var written = MarkdownWriter.Write(blocks);
        Assert.Equal(LiteMarkdown.Describe(blocks), Shape(written));
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void Unchanged_blocks_keep_the_original_text(string text)
    {
        Assert.Equal(text, MarkdownWriter.Compose(LiteMarkdown.Parse(text), text));
    }

    [Fact]
    public void Only_the_edited_block_is_rewritten()
    {
        var original = "* 第一项\n* 第二项\n\n\n第二段  有两个空格\n\n1) 序号";
        var blocks = LiteMarkdown.Parse(original).ToList();
        // 把"第二段"那一块换成加粗
        blocks[2] = new MdBlock(MdBlockKind.Paragraph, [[new MdInline(MdInlineKind.Bold, Children: [new MdInline(MdInlineKind.Text, "改过的")])]]);
        Assert.Equal("* 第一项\n* 第二项\n\n**改过的**\n\n1) 序号", MarkdownWriter.Compose(blocks, original));
    }

    [Fact]
    public void Composing_against_empty_original_works()
    {
        var blocks = new[] { new MdBlock(MdBlockKind.Heading, [[new MdInline(MdInlineKind.Text, "标题")]], 2) };
        Assert.Equal("## 标题", MarkdownWriter.Compose(blocks, ""));
        Assert.Equal("", MarkdownWriter.Compose([], "原来有字"));
    }

    [Fact]
    public void Literal_marker_characters_are_escaped()
    {
        var text = new MdInline(MdInlineKind.Text, "**不是加粗** 和 # 号 ~~ *星*");
        var written = MarkdownWriter.Write([new MdBlock(MdBlockKind.Paragraph, [[text]])]);
        var parsed = LiteMarkdown.Parse(written).Single();
        Assert.Equal("**不是加粗** 和 # 号 ~~ *星*", Dump(parsed.Lines[0]));
        // 段落开头像列表的文字
        var list = MarkdownWriter.Write([new MdBlock(MdBlockKind.Paragraph, [[new MdInline(MdInlineKind.Text, "- 不是列表")]])]);
        Assert.Equal(MdBlockKind.Paragraph, LiteMarkdown.Parse(list).Single().Kind);
    }

    [Fact]
    public void Formatting_whitespace_moves_outside_markers()
    {
        var bold = new MdInline(MdInlineKind.Bold, Children: [new MdInline(MdInlineKind.Text, " 词 ")]);
        var written = MarkdownWriter.Write([new MdBlock(MdBlockKind.Paragraph, [[new MdInline(MdInlineKind.Text, "前"), bold, new MdInline(MdInlineKind.Text, "后")]])]);
        Assert.Equal("前 **词** 后", written);
    }

    [Fact]
    public void Ordered_items_renumber_from_the_first()
    {
        var item = (int n, string t) => new MdBlock(MdBlockKind.Ordered, [[new MdInline(MdInlineKind.Text, t)]], n);
        Assert.Equal("3. 甲\n4. 乙", MarkdownWriter.Write([item(3, "甲"), item(4, "乙")]));
        // 原文都写成 1.，显示是 1、2：没改就照抄
        Assert.Equal("1. 甲\n1. 乙", MarkdownWriter.Compose([item(1, "甲"), item(2, "乙")], "1. 甲\n1. 乙"));
    }

    [Fact]
    public void Random_texts_round_trip()
    {
        const string alphabet = "ab字 *=~`#[]()>-1.\\\nh:/";
        var random = new Random(2101);
        for (var n = 0; n < 4000; n++)
        {
            var chars = new char[random.Next(1, 24)];
            for (var i = 0; i < chars.Length; i++) chars[i] = alphabet[random.Next(alphabet.Length)];
            var text = new string(chars);
            var blocks = LiteMarkdown.Parse(text);
            var written = MarkdownWriter.Write(blocks);
            Assert.True(LiteMarkdown.Describe(blocks) == Shape(written), $"原文：{text}\n写出：{written}");
            Assert.Equal(text, MarkdownWriter.Compose(blocks, text));
        }
    }

    // ---------- 旧摘录兼容 ----------

    [Theory]
    [InlineData("#话题 没有空格", false)]
    [InlineData("# 像标题", true)]
    [InlineData("3*4*5", false)]
    [InlineData("那是 *重点* 吧", true)]
    [InlineData("~~原来的删除线~~", true)]
    [InlineData("**加粗** ==高亮==", false)]
    [InlineData("* 列表项", false)]
    public void Finds_texts_whose_display_changes(string text, bool changed) =>
        Assert.Equal(changed, LiteMarkdown.ChangedByNewRules(text));

    [Theory]
    [InlineData("# 像标题\n那是 *重点* 吧")]
    [InlineData("~~原来的~~ 和 \\~ \\#")]
    [InlineData("* 列表 *斜* **粗**")]
    [InlineData("代码 `a*b*c` 里 *不* 动")]
    public void Escaping_keeps_the_old_display(string text)
    {
        var escaped = LiteMarkdown.EscapeForNewRules(text);
        Assert.NotNull(escaped);
        Assert.Equal(LiteMarkdown.Describe(LiteMarkdown.ParseLegacy(text)), Shape(escaped));
    }
}
