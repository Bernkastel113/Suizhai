using System.Text;
using Suizhai.Core.Export;
using Suizhai.Core.Import;
using Suizhai.Core.Markup;
using Suizhai.Core.Search;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

/// <summary>针对核心存储、搜索、Markdown 解析、导入导出与笔记同步优化的回归测试。</summary>
public class OptimizationRegressionTests
{
    static readonly byte[] SamplePng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    [Fact]
    public void Negated_color_filter_includes_uncolored_excerpts()
    {
        using var t = new TestDb();
        var plain = t.Add("无颜色标签的摘录");
        var red = t.Excerpts.Add(new ExcerptDraft { Body = "红色摘录", ColorLabel = 1 });
        var blue = t.Excerpts.Add(new ExcerptDraft { Body = "蓝色摘录", ColorLabel = 5 });

        var results = t.Search("-color:红");
        Assert.Contains(plain, results);
        Assert.Contains(blue, results);
        Assert.DoesNotContain(red, results);
    }

    [Fact]
    public void Bilingual_and_translation_filters_match_translated_excerpts_only()
    {
        using var t = new TestDb();
        var mono = t.Add("Single language excerpt");
        var bi = t.Excerpts.Add(new ExcerptDraft
        {
            Body = "Bilingual excerpt",
            Translation = "双语摘录",
        });

        Assert.Equal([bi], t.Search("is:bilingual"));
        Assert.Equal([bi], t.Search("has:translation"));
        Assert.Equal([mono], t.Search("-is:bilingual"));
        Assert.Equal("不在 本月 之后保存", SearchSyntax.Describe(Assert.Single(SearchSyntax.Tokenize("-after:本月"))));
        Assert.Equal("不在 本月 之前保存", SearchSyntax.Describe(Assert.Single(SearchSyntax.Tokenize("-before:本月"))));
    }

    [Fact]
    public void LiteMarkdown_handles_brackets_balanced_parens_and_inline_code_inside_bold()
    {
        const string withLink = "[1] 详见 [文档](https://en.wikipedia.org/wiki/C_(programming_language)) 说明";
        var blocks = LiteMarkdown.Parse(withLink);
        var line = Assert.Single(Assert.Single(blocks).Lines);
        Assert.Contains(line, i => i.Kind == MdInlineKind.Link && i.Target == "https://en.wikipedia.org/wiki/C_(programming_language)");
        Assert.Equal("[1] 详见 文档 说明", LiteMarkdown.ToPlainText(withLink));

        const string boldWithCode = "**用 `a**b` 示例**";
        var boldBlocks = LiteMarkdown.Parse(boldWithCode);
        var boldLine = Assert.Single(Assert.Single(boldBlocks).Lines);
        var bold = Assert.Single(boldLine);
        Assert.Equal(MdInlineKind.Bold, bold.Kind);
        Assert.Contains(bold.Children!, c => c.Kind == MdInlineKind.Code && c.Text == "a**b");
    }

    [Fact]
    public void Pinyin_initial_ignores_non_gb2312_traditional_characters()
    {
        Assert.Equal('d', Pinyin.Initial('读'));
        Assert.Equal('x', Pinyin.Initial('习'));
        Assert.Null(Pinyin.Initial('讀'));
        Assert.Null(Pinyin.Initial('習'));
        Assert.Null(Pinyin.Initial('網'));
    }

    [Fact]
    public void TextTidy_preserves_markdown_links_and_urls()
    {
        const string input = "参考 [测试(说明)](https://example.com/path?a=1&b=2) 和 https://example.org/a:b 。";
        var tidied = TextTidy.Tidy(input);
        Assert.Contains("[测试(说明)](https://example.com/path?a=1&b=2)", tidied);
        Assert.Contains("https://example.org/a:b", tidied);
    }

    [Fact]
    public void Import_parsers_handle_tsv_commas_weread_without_author_and_code_blocks()
    {
        var tsv = "正文\t备注\t星标\t颜色\t程序\n你好, 世界\t带, 逗号\t是\t红\tChrome";
        var csvItems = CsvImport.Parse(tsv);
        var row = Assert.Single(csvItems);
        Assert.Equal("你好, 世界", row.Body);
        Assert.Equal("带, 逗号", row.Note);
        Assert.True(row.Starred);
        Assert.Equal(1, row.ColorLabel);
        Assert.Equal("Chrome", row.App);

        const string weread = """
            《无作者书籍》
            >> 第一条划线不能被吞掉

            2026/05/01 发表想法
            很赞的想法
            原文：第一行原文
            第二行原文
            """;
        var wrItems = WeReadNotes.Parse(weread);
        Assert.Equal(2, wrItems.Count);
        Assert.Equal("第一条划线不能被吞掉", wrItems[0].Body);
        Assert.Equal("第一行原文\n第二行原文", wrItems[1].Body);
        Assert.Equal("很赞的想法", wrItems[1].Note);

        const string md = """
            # 第一节
            正文
            ```python
            # 代码里的注释不应切分
            print(1)
            ```

            # 第二节
            另一段
            """;
        var split = TextSplitter.Parse(md, "demo", TextSplit.Heading);
        Assert.Equal(2, split.Count);
        Assert.Contains("# 代码里的注释不应切分", split[0].Body);
    }

    [Fact]
    public void SafeFileName_guards_reserved_device_names_and_surrogate_pairs()
    {
        Assert.NotEqual("CON", MarkdownExporter.SafeFileName("CON"), StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual("nul", MarkdownExporter.SafeFileName("nul"), StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual("COM1", MarkdownExporter.SafeFileName("COM1"), StringComparer.OrdinalIgnoreCase);

        var longEmoji = new string('a', 79) + "😀尾";
        var safe = MarkdownExporter.SafeFileName(longEmoji);
        Assert.False(char.IsHighSurrogate(safe[^1]));
    }

    [Fact]
    public void NotesSync_resolves_block_references_using_final_disambiguated_file_names()
    {
        using var t = new TestDb();
        var folder = Path.Combine(t.Dir, "vault");
        Directory.CreateDirectory(folder);
        // 预先放一个用户自建的同名笔记，迫使随摘把目标来源写成 "同名文章 (2).md"
        File.WriteAllText(Path.Combine(folder, "同名文章.md"), "用户自己的笔记", Encoding.UTF8);

        var targetId = t.Excerpts.Add(new ExcerptDraft
        {
            Body = "被引用的段落",
            Source = new ExcerptSource { Title = "同名文章", App = "Edge", Process = "msedge", Url = "https://example.com/a" },
        });
        t.Excerpts.Add(new ExcerptDraft
        {
            Body = $"参见 [[#{targetId} 被引用]]",
            Source = new ExcerptSource { Title = "引用方", App = "Edge", Process = "msedge", Url = "https://example.com/b" },
        });

        NotesSync.Run(folder, t.Excerpts.AllWithSourceKeys());
        var referencingNote = File.ReadAllText(Path.Combine(folder, "引用方.md"), Encoding.UTF8);
        Assert.Contains($"[[同名文章 (2)#^s{targetId}|被引用]]", referencingNote);
    }

    [Fact]
    public void AttachmentStore_import_touches_timestamp_so_cleanup_keeps_fresh_files()
    {
        using var t = new TestDb();
        var store = new AttachmentStore(t.Db, Path.Combine(t.Dir, "attachments"));
        var source = Path.Combine(t.Dir, "old.png");
        File.WriteAllBytes(source, SamplePng);
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddDays(-10));

        var fileName = new string('a', 64) + ".png";
        store.Import(source, fileName);
        var importedPath = store.PathOf(fileName);
        Assert.True(DateTime.UtcNow - File.GetLastWriteTimeUtc(importedPath) < TimeSpan.FromMinutes(2));

        // 新导入的未绑定附件在 1 小时保护期内不会被立即误删
        Assert.Equal(0, store.CleanupOrphans());
        Assert.True(File.Exists(importedPath));
    }

    [Fact]
    public void AppendBody_on_image_only_excerpt_has_no_leading_blank_lines_and_anki_includes_translation()
    {
        using var t = new TestDb();
        var attachments = new AttachmentStore(t.Db, Path.Combine(t.Dir, "attachments"));
        var saved = attachments.Save(SamplePng, "png", 10, 10);
        var id = t.Excerpts.Add(new ExcerptDraft { Body = "", Attachments = [saved] });

        t.Excerpts.AppendBody(id, "补上的文字");
        Assert.Equal("补上的文字", t.Excerpts.Get(id)!.Body);

        var bi = new Excerpt
        {
            Id = 99, Body = "Hello world", Translation = "你好世界",
            SourceTitle = "Greeting", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
        };
        var anki = Exporters.Anki([bi]);
        Assert.Contains("Hello world", anki);
        Assert.Contains("你好世界", anki);
    }

    [Fact]
    public void Merge_migrates_review_links_and_material_lists_into_kept_excerpt()
    {
        using var t = new TestDb();
        var reviews = new ReviewStore(t.Db);
        var links = new LinkStore(t.Db);
        var materials = new MaterialListStore(t.Db);

        var first = t.Add("第一条");
        var second = t.Add("第二条");
        var third = t.Add("第三条");

        reviews.Add([second], DateTime.Today);
        links.Link(second, third);
        var listId = materials.Create("合并测试清单");
        materials.Add(listId, [second]);

        var undo = t.Excerpts.Merge([first, second]);
        Assert.Equal(first, undo.KeptId);
        Assert.True(reviews.Contains(undo.KeptId));
        Assert.Contains(links.Related(undo.KeptId), r => r.Id == third);
        Assert.Contains(materials.Entries(listId), e => e.ExcerptId == undo.KeptId);
    }

    [Fact]
    public void FormatWordCount_distinguishes_cjk_and_english_text()
    {
        Assert.Equal("4 字", TextUtil.FormatWordCount("正文内容"));
        Assert.Equal("5 词", TextUtil.FormatWordCount("An index is an ordered"));
        Assert.Equal("5 字", TextUtil.FormatWordCount("阅读 Rust 文档"));
    }

    [Fact]
    public void Fenced_code_blocks_parse_round_trip_render_html_and_preserve_indentation()
    {
        const string sample = """
            说明：

            ```csharp
                var url = "https://example.com";

                Console.WriteLine(url);
            ```
            """;
        var blocks = LiteMarkdown.Parse(sample);
        Assert.Equal(2, blocks.Count);
        var code = blocks[1];
        Assert.Equal(MdBlockKind.CodeBlock, code.Kind);
        Assert.Equal("csharp", code.Language);
        Assert.Equal(3, code.Lines.Count);
        Assert.Equal("    var url = \"https://example.com\";", LiteMarkdown.PlainOf(code.Lines[0]));
        Assert.Equal("", LiteMarkdown.PlainOf(code.Lines[1]));
        Assert.Equal("    Console.WriteLine(url);", LiteMarkdown.PlainOf(code.Lines[2]));

        Assert.Equal(sample, MarkdownWriter.Compose(blocks, sample));
        Assert.Equal(LiteMarkdown.Describe(blocks), LiteMarkdown.Describe(LiteMarkdown.Parse(MarkdownWriter.Write(blocks))));

        var html = MarkupHtml.Render(sample);
        Assert.Contains("<pre><code class=\"language-csharp\">", html);
        Assert.Contains("    var url = &quot;https://example.com&quot;;\n\n    Console.WriteLine(url);", html);

        // 未闭合的反引号围栏按普通段落保留
        var unclosed = LiteMarkdown.Parse("```python\nprint(1)");
        Assert.Equal(MdBlockKind.Paragraph, Assert.Single(unclosed).Kind);
    }

    [Fact]
    public void ExcerptStore_update_persists_edited_translation_and_updates_fts()
    {
        using var t = new TestDb();
        var id = t.Excerpts.Add(new ExcerptDraft { Body = "Original sentence", Translation = "旧译文" });
        t.Excerpts.Update(id, "Original sentence", "", CategoryStore.InboxId, [], "", "全新精准译文");

        Assert.Equal("全新精准译文", t.Excerpts.Get(id)!.Translation);
        Assert.Contains(id, t.Search("全新精准译文"));
        Assert.Contains(id, t.Search("is:bilingual"));
    }
}
