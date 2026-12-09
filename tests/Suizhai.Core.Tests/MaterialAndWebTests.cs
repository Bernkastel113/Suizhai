using Suizhai.Core.Export;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

public class MaterialAndWebTests
{
    [Fact]
    public void CreatingAListAndAddingExcerptsCommitsTogether()
    {
        using var t = new TestDb();
        var entry = t.Add("正文");
        var store = new MaterialListStore(t.Db);

        Assert.Throws<InvalidOperationException>(() => store.CreateAndAdd("空清单", [entry + 1]));
        Assert.Empty(store.List());
        Assert.Equal(1, store.CreateAndAdd("资料", [entry, entry]));
        Assert.Equal(entry, Assert.Single(store.Entries(Assert.Single(store.List()).Id)).ExcerptId);
        Assert.Throws<InvalidOperationException>(() => store.CreateAndAdd("资料", [entry]));
        Assert.Single(store.List());
    }

    [Fact]
    public void Text_fragment_preserves_page_anchor_and_replaces_existing_directives()
    {
        var link = WebTextFragment.Create(new Uri("https://example.org/article?x=1#chapter:~:text=old"),
            "**Lazy** loading, useful on re-entry.\n第二行");
        Assert.Equal("https://example.org/article?x=1#chapter:~:text=Lazy%20loading%2C%20useful%20on%20re%2Dentry.%20%E7%AC%AC%E4%BA%8C%E8%A1%8C",
            link!.OriginalString);
        Assert.Null(WebTextFragment.Create(new Uri("https://example.org"), " \n "));
    }

    [Fact]
    public void Text_fragment_truncates_at_a_unicode_scalar()
    {
        var page = new Uri("https://example.org/");
        var prefix = new string('文', 119) + "😀";
        var link = WebTextFragment.Create(page, prefix + "后文");
        Assert.Equal("#:~:text=" + prefix, Uri.UnescapeDataString(link!.Fragment));
    }

    [Fact]
    public void Lists_reference_excerpt_ids_and_keep_independent_order()
    {
        using var t = new TestDb(schemaVersion: 5);
        var a = t.Add("Source A", note: "Note A", title: "Article A");
        var b = t.Excerpts.Add(new ExcerptDraft
        {
            Body = "Source B", Translation = "译文 B", Note = "Note B",
            Source = new ExcerptSource { Title = "Article B", Url = "https://example.org/b" },
        });
        t.Db.Initialize(backupBeforeUpgrade: Path.Combine(t.Dir, "backups"));
        var store = new MaterialListStore(t.Db);
        var list = store.Create("报告");
        var other = store.Create("文章");
        Assert.Equal(2, store.Add(list, [a, b, a]));
        Assert.Equal(2, store.Add(other, [a, b]));
        store.Move(list, b, -1);
        Assert.Equal([b, a], store.Entries(list).Select(entry => entry.ExcerptId));
        Assert.Equal([a, b], store.Entries(other).Select(entry => entry.ExcerptId));
        var text = MarkdownExporter.FormatMaterialList("报告", store.Entries(list).Select(entry => t.Excerpts.Get(entry.ExcerptId)!).ToList());
        Assert.StartsWith("# 报告", text);
        Assert.True(text.IndexOf("Source B", StringComparison.Ordinal) < text.IndexOf("Source A", StringComparison.Ordinal));
        Assert.Contains("https://example.org/b", text);
        Assert.Contains("译文 B", text);
        Assert.Contains("Note A", text);
        t.Excerpts.MoveToTrashMany([b]);
        Assert.True(store.Entries(list)[0].InTrash);
        t.Excerpts.RestoreMany([b]);
        Assert.False(store.Entries(list)[0].InTrash);
        store.Delete(list);
        Assert.NotNull(t.Excerpts.Get(a));
        Assert.Equal(2, store.Entries(other).Count);
        t.Excerpts.MoveToTrashMany([b]);
        t.Excerpts.DeletePermanentlyMany([b]);
        Assert.Equal(a, Assert.Single(store.Entries(other)).ExcerptId);
    }

    [Fact]
    public void MoveTo_reorders_entries_atomically_and_tracks_bilingual_summary()
    {
        using var t = new TestDb();
        var a = t.Add("纯原文 A");
        var b = t.Excerpts.Add(new ExcerptDraft { Body = "Original B", Translation = "译文 B" });
        var c = t.Add("纯原文 C");
        var d = t.Add("纯原文 D");

        Assert.Equal(1, t.Excerpts.BilingualCount());
        Assert.False(t.Excerpts.Summary(a)!.HasTranslation);
        Assert.True(t.Excerpts.Summary(b)!.HasTranslation);

        var store = new MaterialListStore(t.Db);
        var list = store.Create("专题");
        store.Add(list, [a, b, c, d]);

        store.MoveTo(list, d, 0);
        Assert.Equal([d, a, b, c], store.Entries(list).Select(e => e.ExcerptId));

        store.MoveTo(list, d, 2);
        Assert.Equal([a, b, d, c], store.Entries(list).Select(e => e.ExcerptId));

        store.MoveTo(list, a, 99);
        Assert.Equal([b, d, c, a], store.Entries(list).Select(e => e.ExcerptId));
    }
}
