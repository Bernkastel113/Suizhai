using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Suizhai.Core.Export;
using Suizhai.Core.Import;
using Suizhai.Core.Markup;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

/// <summary>M3 第二批：图片附件、新备份格式、关联与引用、导入、导出。</summary>
public class M3DataTests
{
    static readonly byte[] PngA = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
    static readonly byte[] PngB = [0x89, 0x50, 0x4E, 0x47, 4, 5, 6];

    static AttachmentStore Images(TestDb t) => new(t.Db, Path.Combine(t.Dir, "attachments"));

    static long AddImage(TestDb t, AttachmentStore images, byte[] data, string body = "") =>
        t.Excerpts.Add(new ExcerptDraft { Body = body, Attachments = [images.Save(data, "png", 10, 20)], Source = new ExcerptSource { App = "截图" } });

    // ---------- 附件 ----------

    [Fact]
    public void Attachments_are_deduplicated_by_hash_and_allow_empty_body()
    {
        using var t = new TestDb();
        var images = Images(t);
        var a = AddImage(t, images, PngA);
        var b = AddImage(t, images, PngA, "同一张图");
        Assert.Single(Directory.GetFiles(images.Directory));
        Assert.Equal("", t.Excerpts.Get(a)!.Body);
        Assert.Equal(images.ForExcerpt(a)[0].FileName, images.ForExcerpt(b)[0].FileName);
        Assert.Equal(64 + 4, images.ForExcerpt(a)[0].FileName.Length);
        Assert.Equal([a, b], t.Search("has:image").Order());
        Assert.Equal(images.ForExcerpt(a)[0].FileName, t.Excerpts.Query(new ExcerptFilter { Search = "has:image" }).First(e => e.Id == a).Thumbnail);

        // 只有图片的摘录：正文改成空也可以；没有图片的不行
        t.Excerpts.Update(b, "", "", CategoryStore.InboxId, [], "");
        var plain = t.Add("文字");
        Assert.Throws<InvalidOperationException>(() => t.Excerpts.Update(plain, " ", "", CategoryStore.InboxId, [], ""));
        Assert.Throws<InvalidOperationException>(() => t.Excerpts.Add(new ExcerptDraft { Body = "" }));
        // 空正文不算重复
        Assert.Null(t.Excerpts.FindDuplicate(""));
    }

    [Fact]
    public void Attachment_remove_restore_and_orphan_cleanup()
    {
        using var t = new TestDb();
        var images = Images(t);
        var id = AddImage(t, images, PngA, "有图");
        var attachment = images.ForExcerpt(id).Single();
        var removed = images.Remove(attachment.Id)!;
        Assert.Empty(images.ForExcerpt(id));
        images.Restore(removed);
        Assert.Single(images.ForExcerpt(id));

        // 彻底删除摘录：记录跟着删掉，文件留到清理时（刚写的一小时内不删）
        t.Excerpts.MoveToTrash(id);
        t.Excerpts.DeletePermanently(id);
        Assert.Empty(images.All());
        Assert.Equal(0, images.CleanupOrphans());
        File.SetLastWriteTimeUtc(images.PathOf(attachment), DateTime.UtcNow.AddHours(-2));
        Assert.Equal(1, images.CleanupOrphans());
        Assert.False(File.Exists(images.PathOf(attachment)));
    }

    [Fact]
    public void Merge_moves_images_and_undo_moves_them_back()
    {
        using var t = new TestDb();
        var images = Images(t);
        var a = t.Add("文字");
        var b = AddImage(t, images, PngA);
        var undo = t.Excerpts.Merge([a, b]);
        Assert.Single(images.ForExcerpt(a));
        Assert.Equal("文字", t.Excerpts.Get(a)!.Body);
        t.Excerpts.UndoMerge(undo);
        Assert.Empty(images.ForExcerpt(a));
        Assert.Single(images.ForExcerpt(b));
    }

    // ---------- 备份 ----------

    [Fact]
    public void Manual_backup_embeds_images_and_restore_brings_them_back()
    {
        using var t = new TestDb();
        var images = Images(t);
        var id = AddImage(t, images, PngA, "带图的摘录");
        var backups = new BackupService(t.Db, Path.Combine(t.Dir, "backups"), images.Directory);
        var zip = backups.CreateBackup();
        Assert.EndsWith(".zip", zip);
        Assert.Null(BackupService.Validate(zip));
        using (var archive = ZipFile.OpenRead(zip))
        {
            Assert.NotNull(archive.GetEntry("suizhai.db"));
            Assert.NotNull(archive.GetEntry("backup.json"));
            Assert.Single(archive.Entries, e => e.FullName.StartsWith("attachments/", StringComparison.Ordinal));
        }

        // 图片文件丢了、数据也改了：恢复后都回来
        File.Delete(images.PathOf(images.ForExcerpt(id)[0]));
        t.Add("备份之后加的");
        var safety = backups.Restore(zip, out var missing);
        Assert.Equal(0, missing);
        Assert.True(File.Exists(safety));
        Assert.Single(t.Excerpts.Query(new ExcerptFilter()));
        Assert.True(File.Exists(images.PathOf(images.ForExcerpt(id)[0])));
    }

    [Fact]
    public void Auto_backups_share_an_image_pool_that_is_pruned_and_mirrored()
    {
        using var t = new TestDb();
        var images = Images(t);
        var first = AddImage(t, images, PngA, "第一张");
        var dir = Path.Combine(t.Dir, "backups");
        var backups = new BackupService(t.Db, dir, images.Directory);
        var mirror = Path.Combine(t.Dir, "usb");
        var day = new DateTime(2026, 11, 1, 8, 0, 0);

        backups.RunAutoBackupIfDue(day, keep: 2);
        backups.MirrorLatestAutoBackup(mirror, keep: 2);
        var poolFiles = () => Directory.GetFiles(Path.Combine(dir, BackupService.AttachmentFolder)).Select(Path.GetFileName).ToList();
        Assert.Single(poolFiles());
        // zip 里不再打包图片
        using (var archive = ZipFile.OpenRead(backups.AutoBackups()[0].FullName))
            Assert.DoesNotContain(archive.Entries, e => e.FullName.StartsWith("attachments/", StringComparison.Ordinal));
        Assert.Single(Directory.GetFiles(Path.Combine(mirror, BackupService.AttachmentFolder)));

        // 换一张图：两天以后最早那份备份被清理，旧图也从共用文件夹里清掉
        t.Excerpts.MoveToTrash(first);
        t.Excerpts.DeletePermanently(first);
        AddImage(t, images, PngB, "第二张");
        for (var i = 1; i <= 2; i++)
        {
            backups.RunAutoBackupIfDue(day.AddDays(i), keep: 2);
            backups.MirrorLatestAutoBackup(mirror, keep: 2);
        }
        Assert.Equal([AttachmentStore.HashOf(PngB) + ".png"], poolFiles());
        Assert.Equal([AttachmentStore.HashOf(PngB) + ".png"], Directory.GetFiles(Path.Combine(mirror, BackupService.AttachmentFolder)).Select(Path.GetFileName));

        // 从自动备份恢复：图片从旁边的共用文件夹拿
        foreach (var f in Directory.GetFiles(images.Directory)) File.Delete(f);
        backups.Restore(backups.AutoBackups()[0].FullName, out var missing);
        Assert.Equal(0, missing);
        Assert.Single(Directory.GetFiles(images.Directory));
    }

    [Fact]
    public void Old_db_backups_still_restore()
    {
        using var t = new TestDb();
        t.Add("旧格式备份里的");
        var backups = new BackupService(t.Db, Path.Combine(t.Dir, "backups"));
        var old = backups.CreateBackup(Path.Combine(t.Dir, "backups", "旧备份.db"));
        t.Add("之后加的");
        backups.Restore(old);
        Assert.Single(t.Excerpts.Query(new ExcerptFilter()));
        var junk = Path.Combine(t.Dir, "junk.zip");
        File.WriteAllText(junk, "not a zip");
        Assert.NotNull(BackupService.Validate(junk));
    }

    // ---------- 关联与引用 ----------

    [Fact]
    public void Refs_parse_format_and_replace()
    {
        Assert.True(ExcerptRefs.TryParse("#12 开头文字", out var id, out var label));
        Assert.Equal((12L, "开头文字"), (id, label));
        Assert.True(ExcerptRefs.TryParse("#7", out id, out label));
        Assert.Equal((7L, ""), (id, label));
        Assert.False(ExcerptRefs.TryParse("普通的双括号", out _, out _));
        Assert.Equal([3L, 12L], ExcerptRefs.Find("见 [[#3 甲]] 和 [[#12]]，还有 [[#3]]"));
        Assert.Equal("[[#5 这是重点的文字]]", ExcerptRefs.Format(5, "这是**重点**的文字"));
        Assert.Equal("[[#6 一二三四五六七八九十一二三四五六…]]", ExcerptRefs.Format(6, "一二三四五六七八九十一二三四五六七八九十"));
        Assert.Equal("见 <5:甲>", ExcerptRefs.Replace("见 [[#5 甲]]", (i, l) => $"<{i}:{l}>"));
    }

    [Fact]
    public void Links_are_bidirectional_and_refs_show_both_ways()
    {
        using var t = new TestDb();
        var links = new LinkStore(t.Db);
        var a = t.Add("甲");
        var b = t.Add("乙");
        var c = t.Add($"丙引用了甲 [[#{a} 甲]]");
        var d = t.Add("丁", note: $"备注里引用 [[#{a}]] 和不存在的 [[#{a}0]]");

        Assert.True(links.Link(a, b));
        Assert.False(links.Link(b, a));
        Assert.Throws<InvalidOperationException>(() => links.Link(a, a));

        var related = links.Related(a);
        Assert.Equal([(b, RelationKind.Linked), (c, RelationKind.ReferencedBy), (d, RelationKind.ReferencedBy)], related.Select(r => (r.Id, r.Kind)));
        Assert.Equal([(a, RelationKind.Linked)], links.Related(b).Select(r => (r.Id, r.Kind)));
        Assert.Equal([(a, RelationKind.References)], links.Related(c).Select(r => (r.Id, r.Kind)));

        // 进了回收站的不显示
        t.Excerpts.MoveToTrash(b);
        Assert.DoesNotContain(links.Related(a), r => r.Id == b);
        Assert.True(links.Unlink(b, a));
        Assert.Empty(links.All());
    }

    // ---------- 导入 ----------

    [Fact]
    public void Kindle_clippings_chinese_and_english()
    {
        var text = "﻿置身事内 (兰小欢)\r\n- 您在位置 #120-122的标注 | 添加于 2021年3月4日星期四 下午9:30:12\r\n\r\n第一段标注\r\n==========\r\n" +
                   "置身事内 (兰小欢)\r\n- 您在位置 #121 的笔记 | 添加于 2021年3月4日星期四 下午9:31:00\r\n\r\n我的想法\r\n==========\r\n" +
                   "置身事内 (兰小欢)\r\n- 您在位置 #130 的书签 | 添加于 2021年3月4日星期四 下午9:32:00\r\n\r\n\r\n==========\r\n" +
                   "Sapiens (Yuval Noah Harari)\r\n- Your Highlight on page 12 | Location 170-171 | Added on Thursday, March 4, 2021 9:30:12 PM\r\n\r\nAn English highlight\r\n==========\r\n";
        var items = KindleClippings.Parse(text);
        Assert.Equal(2, items.Count);
        Assert.Equal("第一段标注", items[0].Body);
        Assert.Equal("置身事内（兰小欢）", items[0].Title);
        Assert.Equal("我的想法\nKindle 位置 120-122", items[0].Note);
        Assert.Equal(new DateTime(2021, 3, 4, 21, 30, 12), items[0].CreatedAt);
        Assert.Equal("Kindle", items[0].App);
        Assert.Equal("Sapiens（Yuval Noah Harari）", items[1].Title);
        Assert.Contains("第 12 页", items[1].Note);
        Assert.Equal(new DateTime(2021, 3, 4, 21, 30, 12), items[1].CreatedAt);
    }

    [Fact]
    public void WeRead_notes_split_by_chapter_and_keep_thoughts()
    {
        var text = "《置身事内》\n兰小欢\n3个笔记\n\n◆ 前言\n\n>> 第一段划线\n\n◆ 第一章 地方政府\n\n>> 第二段划线\n接着一行\n\n2021/03/04发表想法\n这是我的想法\n原文：被评论的原文\n";
        var items = WeReadNotes.Parse(text);
        Assert.Equal(3, items.Count);
        Assert.Equal("第一段划线", items[0].Body);
        Assert.Equal("章节：前言", items[0].Note);
        Assert.Equal("第二段划线\n接着一行", items[1].Body);
        Assert.Equal("被评论的原文", items[2].Body);
        Assert.Equal("这是我的想法\n章节：第一章 地方政府", items[2].Note);
        Assert.All(items, i => Assert.Equal("置身事内（兰小欢）", i.Title));
    }

    [Fact]
    public void Text_split_modes()
    {
        var md = "---\ntitle: x\n---\n# 标题一\n第一段\n\n第二段\n\n## 标题二\n第三段\n";
        Assert.Equal(3, TextSplitter.Parse(md, "笔记", TextSplit.Paragraph).Count);
        var byHeading = TextSplitter.Parse(md, "笔记", TextSplit.Heading);
        Assert.Equal(2, byHeading.Count);
        Assert.StartsWith("# 标题一", byHeading[0].Body);
        Assert.Single(TextSplitter.Parse(md, "笔记", TextSplit.WholeFile));
        Assert.Equal("笔记", byHeading[0].Title);
    }

    [Fact]
    public void Csv_import_handles_quotes_and_headers()
    {
        var csv = "正文,备注,标签,分类,来源,时间\r\n\"有逗号, 和\"\"引号\"\"\n还有换行\",想法,读书 好句,读书,某本书,2024-05-06\r\n第二条,,,,,\r\n";
        var items = CsvImport.Parse(csv);
        Assert.Equal(2, items.Count);
        Assert.Equal("有逗号, 和\"引号\"\n还有换行", items[0].Body);
        Assert.Equal(["读书", "好句"], items[0].Tags);
        Assert.Equal("读书", items[0].Category);
        Assert.Equal(new DateTime(2024, 5, 6), items[0].CreatedAt);
        // 没有认得的表头：第一列当正文
        Assert.Equal(["一", "二"], CsvImport.Parse("一,x\n二,y").Select(i => i.Body));
    }

    [Fact]
    public void Detector_recognizes_formats()
    {
        using var t = new TestDb();
        string Write(string name, string content)
        {
            var p = Path.Combine(t.Dir, name);
            File.WriteAllText(p, content, Encoding.UTF8);
            return p;
        }
        Assert.Equal(ImportFormat.Kindle, ImportDetector.Detect(Write("My Clippings.txt", "书 (人)\n- 您在位置 #1 的标注 | 添加于 2021年1月1日\n\n内容\n==========\n")));
        Assert.Equal(ImportFormat.WeRead, ImportDetector.Detect(Write("weread.txt", "《书》\n作者\n\n◆ 第一章\n\n>> 划线\n")));
        Assert.Equal(ImportFormat.Csv, ImportDetector.Detect(Write("a.csv", "正文\nx")));
        Assert.Equal(ImportFormat.Text, ImportDetector.Detect(Write("a.md", "# 标题")));
        Assert.Equal(ImportFormat.Suizhai, ImportDetector.Detect(Path.Combine(t.Dir, "x.zip")));
        // GBK 编码的老文本文件
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Path.Combine(t.Dir, "gbk.txt");
        File.WriteAllBytes(gbk, Encoding.GetEncoding(936).GetBytes("中文内容"));
        Assert.Equal("中文内容", ImportDetector.ReadText(gbk));
    }

    [Fact]
    public void Import_skips_duplicates_creates_categories_and_keeps_dates()
    {
        using var t = new TestDb();
        t.Add("已经有的");
        var items = new List<ImportItem>
        {
            new() { Body = "已经有的", Title = "书" },
            new() { Body = "新的一条", Title = "书", Category = "读书", CreatedAt = new DateTime(2020, 1, 2, 3, 4, 5), Tags = ["好句"] },
            new() { Body = "新的一条", Title = "书" },
            new() { Body = "收件箱里的", Starred = true, ColorLabel = 4 },
        };
        var preview = ImportService.Preview(t.Excerpts, items);
        Assert.Equal((2, 2), (preview.New, preview.Duplicates));
        var result = ImportService.Import(t.Excerpts, t.Categories, null, preview, CategoryStore.InboxId, "import-test");
        Assert.Equal(2, result.Added.Count);
        Assert.Equal(2, result.Skipped);
        var added = t.Excerpts.Get(result.Added[0])!;
        Assert.Equal("读书", added.CategoryName);
        Assert.Equal(new DateTime(2020, 1, 2, 3, 4, 5), added.CreatedAt.ToLocalTime());
        Assert.Equal("书", added.SourceTitle);
        var starred = t.Excerpts.Get(result.Added[1])!;
        Assert.True(starred.IsStarred);
        Assert.Equal(4, starred.ColorLabel);
        Assert.Equal("收件箱", starred.CategoryName);
    }

    [Fact]
    public void Import_from_another_suizhai_backup_with_images()
    {
        using var source = new TestDb();
        var images = Images(source);
        var cat = source.Categories.Create("技术");
        source.Excerpts.Add(new ExcerptDraft { Body = "带图的", CategoryId = cat, Tags = ["a"], Attachments = [images.Save(PngA, "png", 1, 1)] });
        var trashed = source.Add("回收站里的");
        source.Excerpts.MoveToTrash(trashed);
        var zip = new BackupService(source.Db, Path.Combine(source.Dir, "backups"), images.Directory).CreateBackup();

        using var target = new TestDb();
        var targetImages = Images(target);
        var read = ImportService.Read(zip, ImportFormat.Suizhai, TextSplit.Paragraph, Path.Combine(target.Dir, "tmp"));
        Assert.Single(read);
        Assert.Equal("技术", read[0].Category);
        Assert.Single(read[0].Images);
        var result = ImportService.Import(target.Excerpts, target.Categories, targetImages, ImportService.Preview(target.Excerpts, read),
            CategoryStore.InboxId, "import-suizhai");
        var e = target.Excerpts.Get(result.Added.Single())!;
        Assert.Equal(["a"], e.Tags);
        Assert.Equal("技术", e.CategoryName);
        Assert.Single(targetImages.ForExcerpt(e.Id));
        Assert.True(File.Exists(targetImages.PathOf(targetImages.ForExcerpt(e.Id)[0])));
    }

    // ---------- 导出 ----------

    [Fact]
    public void Html_csv_anki_and_json_exports()
    {
        using var t = new TestDb();
        var images = Images(t);
        var id = t.Excerpts.Add(new ExcerptDraft
        {
            Body = "要==记住==的，带<尖括号>", Note = "备注, 有逗号", Tags = ["读 书"], Attachments = [images.Save(PngA, "png", 1, 1)],
            Source = new ExcerptSource { App = "Edge", Title = "好文章 - Microsoft Edge", Url = "https://example.com/a" },
        });
        var items = t.Excerpts.QueryFull(new ExcerptFilter());
        var set = new ExportSet(items, new Dictionary<long, IReadOnlyList<string>> { [id] = [images.PathOf(images.ForExcerpt(id)[0])] });

        var html = Exporters.Html("好文章", set, DateTime.UtcNow);
        Assert.Contains("<mark>记住</mark>", html);
        Assert.Contains("&lt;尖括号&gt;", html);
        Assert.Contains("data:image/png;base64,", html);
        Assert.Contains("https://example.com/a", html);

        var csv = Exporters.Csv(items);
        Assert.StartsWith("保存时间,", csv);
        Assert.Contains("\"备注, 有逗号\"", csv);
        Assert.Single(CsvReader.Parse(csv).Skip(1));

        var anki = Exporters.Anki(items);
        Assert.StartsWith("#separator:Comma\r\n#html:true\r\n#tags column:3\r\n", anki);
        Assert.Contains("读_书 随摘", anki);
        Assert.Contains("<mark>记住</mark>", anki);

        var json = JsonDocument.Parse(Exporters.Json(t.Categories.List(), set, [], new Dictionary<long, Review.ReviewItem>(), [], DateTime.UtcNow));
        var excerpt = json.RootElement.GetProperty("excerpts")[0];
        Assert.Equal("要==记住==的，带<尖括号>", excerpt.GetProperty("body").GetString());
        Assert.Equal(images.ForExcerpt(id)[0].FileName, excerpt.GetProperty("images")[0].GetString());
    }

    [Fact]
    public void Notes_sync_copies_images_and_turns_refs_into_block_links()
    {
        using var t = new TestDb();
        var images = Images(t);
        var a = t.Excerpts.Add(new ExcerptDraft
        {
            Body = "被引用的", Attachments = [images.Save(PngA, "png", 1, 1)],
            Source = new ExcerptSource { App = "Edge", Title = "甲文章", Url = "https://a.com/1" },
        });
        t.Excerpts.Add(new ExcerptDraft
        {
            Body = $"引用 [[#{a} 那一段]]", Source = new ExcerptSource { App = "Edge", Title = "乙文章", Url = "https://a.com/2" },
        });
        var folder = Path.Combine(t.Dir, "vault");
        var map = images.All().GroupBy(x => x.ExcerptId).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(images.PathOf).ToList());
        NotesSync.Run(folder, t.Excerpts.AllWithSourceKeys(), null, id => map.TryGetValue(id, out var l) ? l : []);

        var noteA = File.ReadAllText(Path.Combine(folder, "甲文章.md"));
        var noteB = File.ReadAllText(Path.Combine(folder, "乙文章.md"));
        Assert.Contains($"![[附件/{images.All()[0].FileName}]]", noteA);
        Assert.Contains($" ^s{a}\n", noteA);
        Assert.Contains($"[[甲文章#^s{a}|那一段]]", noteB);
        Assert.True(File.Exists(Path.Combine(folder, "附件", images.All()[0].FileName)));
    }
}
