using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Suizhai.Core.Markup;
using Suizhai.Ui.Editor;

namespace Suizhai.Tests;

/// <summary>2.1 的富文本编辑器：正文和编辑器内容之间的转换、格式命令、输入时的自动格式、网页粘贴。</summary>
public class EditorTests
{
    /// <summary>WPF 的文档对象要在 STA 线程上创建。</summary>
    static void Sta(Action action)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
    }

    static readonly EditorStyle Style = new(16, Brushes.Khaki, Brushes.SeaGreen, Brushes.Gray, EditorStyle.DefaultCodeFont);

    static FlowDocument Load(string text)
    {
        var doc = new FlowDocument { FontSize = 16 };
        foreach (var block in EditorDocument.Build(LiteMarkdown.Parse(text), Style, null)) doc.Blocks.Add(block);
        return doc;
    }

    static string Save(FlowDocument doc, string? original = null) =>
        MarkdownWriter.Compose(EditorDocument.Read(doc, 16, EditorDocument.Range.All), original);

    public static TheoryData<string> Samples => new()
    {
        "普通的一段文字",
        "第一行\n第二行\n\n第二段",
        "这是**重点**和==划线==，还有*斜体*与~~删除~~，`代码`，***又粗又斜***",
        "# 标题\n正文\n## 小标题 带**加粗**\n### 更小",
        "> 引用一\n> 引用二\n\n- 项目一\n- 项目二\n\n3. 第三\n4. 第四",
        "看[这里](https://example.com/a)，或者 https://example.com/b 。",
        "见 [[#12 开头几个字]] 那条",
        "* 星号列表\n+ 加号列表\n1) 括号序号\n1) 也是一",
        "算式 3*4*5 和 a == b，路径 C:\\Users\\a",
        "\\- 不是列表\n\\# 不是标题",
        "  前面有空格\n\n\n\n多个空行之后\n",
        "**没闭合 ~~也没闭合 *还是没有",
        "## 缓存的三个问题\n\n面试时要能**一句话说清楚**，*别背定义*：\n\n- 穿透：查询==根本不存在==的数据\n- 击穿\n\n> 先保证正确。\n\n参考 `SETNX`，详见 https://example.com/redis-lock 。",
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public void Opening_and_saving_without_edits_keeps_every_character(string text) => Sta(() =>
    {
        var doc = Load(text);
        Assert.Equal(text, Save(doc, text));
        // 不对照原文时，写出来的样子也一样
        Assert.Equal(LiteMarkdown.Describe(LiteMarkdown.Parse(text)), LiteMarkdown.Describe(LiteMarkdown.Parse(Save(doc))));
    });

    [Fact]
    public void Formatting_applied_in_the_editor_is_written_as_markdown() => Sta(() =>
    {
        var doc = Load("这是重点内容");
        var p = (Paragraph)doc.Blocks.FirstBlock;
        var run = (Run)p.Inlines.FirstInline;
        var start = run.ContentStart.GetPositionAtOffset(2)!;
        var end = run.ContentStart.GetPositionAtOffset(4)!;
        new TextRange(start, end).ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);
        Assert.Equal("这是**重点**内容", Save(doc, "这是重点内容"));

        var all = new TextRange(p.ContentStart, p.ContentEnd);
        all.ApplyPropertyValue(Inline.TextDecorationsProperty, TextDecorations.Strikethrough);
        Assert.Equal("~~这是**重点**内容~~", Save(doc));
    });

    [Fact]
    public void Headings_and_quotes_follow_paragraph_format() => Sta(() =>
    {
        var doc = Load("标题\n\n引用\n\n正文");
        var paragraphs = doc.Blocks.OfType<Paragraph>().ToList();
        EditorDocument.MakeHeading(paragraphs[0], 2, 16);
        EditorDocument.MakeQuote(paragraphs[1], Style);
        Assert.Equal("## 标题\n\n> 引用\n\n正文", Save(doc));
        EditorDocument.ClearHeading(paragraphs[0]);
        EditorDocument.ClearQuote(paragraphs[1]);
        Assert.Equal("标题\n\n引用\n\n正文", Save(doc));
    });

    [Fact]
    public void Only_edited_paragraph_changes_in_saved_text() => Sta(() =>
    {
        const string original = "* 原样的列表\n\n\n第二段\n\n1) 序号";
        var doc = Load(original);
        var second = doc.Blocks.OfType<Paragraph>().First();
        ((Run)second.Inlines.FirstInline).Text = "改过的第二段";
        Assert.Equal("* 原样的列表\n\n改过的第二段\n\n1) 序号", Save(doc, original));
    });

    [Fact]
    public void Literal_markers_typed_as_text_are_escaped() => Sta(() =>
    {
        var doc = Load("");
        var p = (Paragraph)doc.Blocks.FirstBlock;
        p.Inlines.Add(new Run("**不是加粗** 和 # 号"));
        var saved = Save(doc);
        Assert.Equal("**不是加粗** 和 # 号", LiteMarkdown.ToPlainText(saved));
    });

    [Fact]
    public void Reading_a_range_gives_piece_and_rest() => Sta(() =>
    {
        var doc = Load("# 标题\n\n第一段**加粗**\n\n第二段");
        var paragraphs = doc.Blocks.OfType<Paragraph>().ToList();
        var range = new EditorDocument.Range(paragraphs[1].ContentStart, paragraphs[1].ContentEnd, false);
        Assert.Equal("第一段**加粗**", MarkdownWriter.Write(EditorDocument.Read(doc, 16, range)));
        Assert.Equal("# 标题\n\n第二段", MarkdownWriter.Write(EditorDocument.Read(doc, 16, range with { Exclude = true })));
    });

    [Fact]
    public void Refs_are_kept_whole() => Sta(() =>
    {
        var doc = Load("见 [[#12 开头]] 那条");
        var p = (Paragraph)doc.Blocks.FirstBlock;
        var link = p.Inlines.OfType<Hyperlink>().Single();
        Assert.Equal("#12 开头", EditorDocument.RefRaw(link));
        // 只选中引用的一部分，也算整个引用
        var range = new EditorDocument.Range(link.ContentStart.GetPositionAtOffset(1)!, link.ContentEnd, false);
        Assert.Equal("[[#12 开头]]", MarkdownWriter.Write(EditorDocument.Read(doc, 16, range)));
    });

    // ---------- 编辑器控件 ----------

    [Fact]
    public void Editor_writes_back_changes_and_keeps_original_when_unchanged() => Sta(() =>
    {
        var editor = new MarkupEditor { Markdown = "* 列表\n\n段落" };
        Assert.Equal("* 列表\n\n段落", editor.Markdown);
        var paragraph = editor.Document.Blocks.OfType<Paragraph>().Single();
        editor.Selection.Select(paragraph.ContentStart, paragraph.ContentEnd);
        editor.ToggleBold();
        Assert.Equal("* 列表\n\n**段落**", editor.Markdown);
        editor.ToggleBold();
        Assert.Equal("* 列表\n\n段落", editor.Markdown);
    });

    [Theory]
    [InlineData("- ", "- 项目", "项目")]
    [InlineData("1. ", "1. 第一", "第一")]
    [InlineData("> ", "> 引用", "引用")]
    [InlineData("## ", "## 标题", "标题")]
    public void Typing_markdown_prefix_converts_paragraph(string prefix, string expected, string rest) => Sta(() =>
    {
        var editor = new MarkupEditor { Markdown = "" };
        var p = (Paragraph)editor.Document.Blocks.FirstBlock;
        p.Inlines.Add(new Run(prefix));
        editor.CaretPosition = p.ContentEnd;
        editor.TryBlockShortcut();
        editor.CaretPosition.InsertTextInRun(rest);
        Assert.Equal(expected, editor.Markdown);
    });

    [Theory]
    [InlineData("这是**重点", "**", "这是**重点**")]
    [InlineData("这是*斜体", "*", "这是*斜体*")]
    [InlineData("这是~~删除", "~~", "这是~~删除~~")]
    [InlineData("这是==划线", "==", "这是==划线==")]
    [InlineData("用 `git", "`", "用 `git`")]
    public void Typing_closing_marker_converts_inline(string typed, string closing, string expected) => Sta(() =>
    {
        var editor = new MarkupEditor { Markdown = "" };
        var p = (Paragraph)editor.Document.Blocks.FirstBlock;
        p.Inlines.Add(new Run(typed + closing));
        editor.CaretPosition = p.ContentEnd;
        editor.TryInlineShortcut();
        Assert.Equal(expected, editor.Markdown);
        // 标记已经去掉，变成了格式
        Assert.DoesNotContain(closing, new TextRange(p.ContentStart, p.ContentEnd).Text);
    });

    [Fact]
    public void Heading_and_list_commands_round_trip() => Sta(() =>
    {
        var editor = new MarkupEditor { Markdown = "一\n\n二" };
        var paragraphs = editor.Document.Blocks.OfType<Paragraph>().ToList();
        editor.Selection.Select(paragraphs[0].ContentStart, paragraphs[0].ContentStart);
        editor.SetHeading(1);
        Assert.Equal("# 一\n\n二", editor.Markdown);
        editor.SetHeading(1);
        Assert.Equal("一\n\n二", editor.Markdown);
        editor.Selection.Select(paragraphs[0].ContentStart, paragraphs[1].ContentEnd);
        editor.ToggleList(System.Windows.TextMarkerStyle.Decimal);
        Assert.Equal("1. 一\n2. 二", editor.Markdown);
        editor.ToggleList(System.Windows.TextMarkerStyle.Disc);
        Assert.Equal("- 一\n- 二", editor.Markdown);
        editor.ToggleList(System.Windows.TextMarkerStyle.Disc);
        Assert.Equal("一\n\n二", editor.Markdown);
        editor.ToggleQuote();
        Assert.Equal("> 一\n\n> 二", editor.Markdown);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Backspace_after_ref_deletes_it_whole(bool caretInside) => Sta(() =>
    {
        var editor = new MarkupEditor { Markdown = "见 [[#12 开头]]。" };
        var p = (Paragraph)editor.Document.Blocks.FirstBlock;
        var link = p.Inlines.OfType<Hyperlink>().Single();
        editor.CaretPosition = caretInside ? link.ContentEnd : link.ElementEnd;
        Assert.True(editor.OnBackspace());
        Assert.Equal("见 。", editor.Markdown);
    });

    [Fact]
    public void Delete_before_ref_deletes_it_whole_and_plain_backspace_is_untouched() => Sta(() =>
    {
        var editor = new MarkupEditor { Markdown = "见 [[#12 开头]]。" };
        var p = (Paragraph)editor.Document.Blocks.FirstBlock;
        var link = p.Inlines.OfType<Hyperlink>().Single();
        // 引用前面：退格删的是前面的空格（交给编辑器自己处理）
        editor.CaretPosition = link.ElementStart;
        Assert.False(editor.OnBackspace());
        Assert.True(editor.OnDelete());
        Assert.Equal("见 。", editor.Markdown);
    });

    [Fact]
    public void Split_selection_returns_remaining_and_piece() => Sta(() =>
    {
        var editor = new MarkupEditor { Markdown = "# 标题\n\n留下的\n\n拆走的**粗**" };
        var last = editor.Document.Blocks.OfType<Paragraph>().Last();
        editor.Selection.Select(last.ContentStart, last.ContentEnd);
        var split = editor.SplitSelection();
        Assert.NotNull(split);
        Assert.Equal("# 标题\n\n留下的", split.Value.Remaining);
        Assert.Equal("拆走的**粗**", split.Value.Piece);
    });

    // ---------- 网页粘贴 ----------

    [Fact]
    public void Html_paste_keeps_supported_formats_only()
    {
        const string html = "Version:0.9\r\nStartHTML:0\r\n<html><body><!--StartFragment-->"
                            + "<h2>标题</h2><p style=\"color:red\">这是<b>粗</b>、<em>斜</em>和<a href=\"https://x.com/a\">链接</a>"
                            + "<span style=\"font-weight:700\">样式粗</span></p><ul><li>一</li><li>二</li></ul>"
                            + "<blockquote><p>引用</p></blockquote><script>alert(1)</script><p>a&amp;b&nbsp;c</p>"
                            + "<!--EndFragment--></body></html>";
        var written = MarkdownWriter.Write(HtmlClipboard.ToBlocks(html));
        Assert.Equal("## 标题\n\n这是**粗**、*斜*和[链接](https://x.com/a)**样式粗**\n\n- 一\n- 二\n\n> 引用\n\na&b\u00A0c", written);
    }

    [Fact]
    public void Fullwidth_digit_list_prefix_does_not_throw() => Sta(() =>
    {
        var editor = new MarkupEditor { Markdown = "１. " };
        var p = (Paragraph)editor.Document.Blocks.FirstBlock;
        editor.CaretPosition = p.ContentEnd;
        // 触发段落快捷转换不应因全角数字抛 FormatException
        editor.TryBlockShortcut();
        Assert.Equal("１. ", editor.Markdown);
    });

    [Fact]
    public void SelectionContainsLink_detects_nested_hyperlink_and_excerpt_ref() => Sta(() =>
    {
        var editor = new MarkupEditor { Markdown = "前文 [链接](https://example.com) 后文" };
        var p = (Paragraph)editor.Document.Blocks.FirstBlock;
        editor.Selection.Select(p.ContentStart, p.ContentEnd);
        Assert.True(editor.SelectionContainsLink());

        var refEditor = new MarkupEditor { Markdown = "前文 [[#12 示例]] 后文" };
        var rp = (Paragraph)refEditor.Document.Blocks.FirstBlock;
        refEditor.Selection.Select(rp.ContentStart, rp.ContentEnd);
        Assert.True(refEditor.SelectionContainsLink());
        // 空选区光标落在摘录引用内部时，同样必须拦截嵌套 Hyperlink
        var refLink = rp.Inlines.OfType<Hyperlink>().Single();
        var refRun = refLink.Inlines.OfType<Run>().First();
        refEditor.CaretPosition = refRun.ContentStart.GetPositionAtOffset(1);
        Assert.True(refEditor.Selection.IsEmpty);
        Assert.True(refEditor.SelectionContainsLink());

        var plainEditor = new MarkupEditor { Markdown = "纯文字内容" };
        var pp = (Paragraph)plainEditor.Document.Blocks.FirstBlock;
        plainEditor.Selection.Select(pp.ContentStart, pp.ContentEnd);
        Assert.False(plainEditor.SelectionContainsLink());
    });

    [Fact]
    public void Neutral_page_backgrounds_are_not_treated_as_highlights_while_markers_are() => Sta(() =>
    {
        Assert.False(EditorDocument.IsHighlightBackground(Brushes.White));
        Assert.False(EditorDocument.IsHighlightBackground(new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xFA))));
        Assert.False(EditorDocument.IsHighlightBackground(new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14))));
        Assert.True(EditorDocument.IsHighlightBackground(new SolidColorBrush(Color.FromRgb(0xFB, 0xE3, 0xB1))));
        Assert.True(EditorDocument.IsHighlightBackground(new SolidColorBrush(Color.FromRgb(0x4B, 0x3E, 0x26))));

        var doc = new FlowDocument { FontSize = 16 };
        var p = new Paragraph();
        p.Inlines.Add(new Run("白底文字") { Background = Brushes.White });
        p.Inlines.Add(new Run("重点文字") { Background = new SolidColorBrush(Color.FromRgb(0xFB, 0xE3, 0xB1)) });
        doc.Blocks.Add(p);
        Assert.Equal("白底文字==重点文字==", Save(doc));
    });

    [Fact]
    public void ToggleCode_recognizes_courier_font_family() => Sta(() =>
    {
        var editor = new MarkupEditor { Markdown = "示例" };
        var p = (Paragraph)editor.Document.Blocks.FirstBlock;
        var run = (Run)p.Inlines.FirstInline;
        run.FontFamily = new FontFamily("Courier New");
        editor.Selection.Select(p.ContentStart, p.ContentEnd);
        editor.ToggleCode();
        Assert.Equal("示例", editor.Markdown);
    });

    [Fact]
    public void Code_block_round_trips_through_editor_and_html_pre_paste() => Sta(() =>
    {
        const string md = "```py\ndef hello():\n    return 42\n```";
        var editor = new MarkupEditor { Markdown = md };
        Assert.Equal(md, editor.Markdown);
        var p = Assert.Single(editor.Document.Blocks.OfType<Paragraph>());
        Assert.True(EditorDocument.IsCodeBlock(p));

        editor.Selection.Select(p.ContentStart, p.ContentEnd);
        editor.ToggleCodeBlock();
        Assert.False(EditorDocument.IsCodeBlock(p));

        var shortcutEditor = new MarkupEditor { Markdown = "" };
        var sp = (Paragraph)shortcutEditor.Document.Blocks.FirstBlock;
        sp.Inlines.Add(new Run("```go "));
        shortcutEditor.CaretPosition = sp.ContentEnd;
        shortcutEditor.TryBlockShortcut();
        shortcutEditor.CaretPosition.InsertTextInRun("fmt.Println(1)");
        Assert.Equal("```go\nfmt.Println(1)\n```", shortcutEditor.Markdown);

        const string html = "<html><body><!--StartFragment--><pre><code>line1\n  line2</code></pre><!--EndFragment--></body></html>";
        var blocks = HtmlClipboard.ToBlocks(html);
        var codeBlock = Assert.Single(blocks);
        Assert.Equal(MdBlockKind.CodeBlock, codeBlock.Kind);
        Assert.Equal("```\nline1\n  line2\n```", MarkdownWriter.Write(blocks));
    });
}
