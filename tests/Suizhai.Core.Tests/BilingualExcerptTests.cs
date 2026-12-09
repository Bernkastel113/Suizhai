using Suizhai.Core.Export;
using Suizhai.Core.Import;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

public class BilingualExcerptTests
{
    [Fact]
    public void V4_excerpt_accepts_a_translation_without_changing_original_or_metadata()
    {
        using var t = new TestDb(schemaVersion: 4);
        var id = t.Add("Lazy loading", note: "我的备注", tags: "性能", title: "Web guide");
        var backups = Path.Combine(t.Dir, "backups");
        t.Db.Initialize(backupBeforeUpgrade: backups);

        Assert.Single(Directory.GetFiles(backups, "*v4*"));
        Assert.Equal("", t.Excerpts.Get(id)!.Translation);
        Assert.False(t.Excerpts.TryAddTranslation(id, "Another text", "不应匹配"));
        Assert.True(t.Excerpts.TryAddTranslation(id, "Lazy loading", "延迟加载"));
        Assert.False(t.Excerpts.TryAddTranslation(id, "Lazy loading", "不会覆盖"));
        var excerpt = t.Excerpts.Get(id)!;
        Assert.Equal("Lazy loading", excerpt.Body);
        Assert.Equal("我的备注", excerpt.Note);
        Assert.Equal(["性能"], excerpt.Tags);
        Assert.Equal("Web guide", excerpt.SourceTitle);
        Assert.Equal("延迟加载", excerpt.Translation);
        Assert.Equal(id, t.Excerpts.FindDuplicate("Lazy loading")!.Id);
        Assert.Null(t.Excerpts.FindDuplicate("延迟加载"));
        Assert.Equal([id], t.Search("延迟"));
        Assert.Equal([id], t.Search("延迟加载"));
    }

    [Fact]
    public void New_translation_survives_export_backup_import_and_merge_undo()
    {
        using var t = new TestDb();
        var original = new ExcerptDraft
        {
            Body = "First paragraph", Translation = "第一段译文\n保留换行", Note = "读书备注",
            Source = new ExcerptSource { Title = "Guide", Url = "https://example.org/guide" },
        };
        var id = t.Excerpts.Add(original);
        var second = t.Excerpts.Add(new ExcerptDraft { Body = "Second paragraph", Translation = "第二段译文" });
        var undo = t.Excerpts.Merge([id, second]);
        Assert.Contains("第二段译文", t.Excerpts.Get(id)!.Translation);
        t.Excerpts.UndoMerge(undo);

        var excerpt = t.Excerpts.Get(id)!;
        Assert.Equal(original.Translation, excerpt.Translation);
        Assert.Contains("> 第一段译文", MarkdownExporter.FormatOne(excerpt));
        Assert.Contains("> 第一段译文", MarkdownExporter.FormatSourceNote("Guide", [excerpt], DateTime.Now));
        Assert.Contains("> 第一段译文", NotesSync.FormatNote("Guide", [excerpt]));
        var path = new BackupService(t.Db, Path.Combine(t.Dir, "backups")).CreateBackup();
        var imported = SuizhaiImport.Read(path, Path.Combine(t.Dir, "import"));
        var match = Assert.Single(imported, e => e.Body == original.Body);
        Assert.Equal(original.Translation, match.Translation);
        Assert.Equal(original.Source.Url, match.Url);
    }
}
