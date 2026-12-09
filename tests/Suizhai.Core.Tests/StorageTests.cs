using Microsoft.Data.Sqlite;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

public class StorageTests
{
    [Fact]
    public void Initialize_creates_inbox_and_latest_version()
    {
        using var t = new TestDb();
        var cats = t.Categories.List();
        Assert.Single(cats);
        Assert.True(cats[0].IsInbox);
        Assert.Equal("收件箱", cats[0].Name);
        using var conn = t.Db.Open();
        Assert.Equal(Migrations.LatestVersion, Migrations.CurrentVersion(conn));
    }

    [Fact]
    public void Initialize_twice_is_harmless()
    {
        using var t = new TestDb();
        t.Add("hello");
        t.Db.Initialize();
        Assert.Equal(1, t.Categories.TotalCount());
    }

    [Fact]
    public void Add_and_get_round_trips_all_fields()
    {
        using var t = new TestDb();
        var cat = t.Categories.Create("读书");
        var body = "第一行\r\n第二行\n\n😀 emoji";
        var id = t.Excerpts.Add(new ExcerptDraft
        {
            Body = body,
            Note = " 我的备注 ",
            CategoryId = cat,
            Tags = ["标签A", "tagB", "标签a"],
            Source = new ExcerptSource { App = "Microsoft Edge", Process = "msedge", Title = "某网页", Url = "https://example.com/x", CaptureMethod = "clipboard" },
        });
        var e = t.Excerpts.Get(id)!;
        Assert.Equal(body, e.Body);
        Assert.Equal("我的备注", e.Note);
        Assert.Equal("读书", e.CategoryName);
        Assert.Equal(2, e.Tags.Count);
        Assert.Equal("Microsoft Edge", e.SourceApp);
        Assert.Equal("https://example.com/x", e.SourceUrl);
        Assert.Equal("clipboard", e.CaptureMethod);
        Assert.Null(e.DeletedAt);
    }

    [Fact]
    public void Data_survives_reopen()
    {
        using var t = new TestDb();
        var id = t.Add("持久化", note: "n", tags: "x y");
        Database.ReleaseFileHandles();
        var reopened = new Database(t.Db.FilePath);
        reopened.Initialize();
        var e = new ExcerptStore(reopened).Get(id)!;
        Assert.Equal("持久化", e.Body);
        Assert.Equal(["x", "y"], e.Tags.Order());
    }

    [Fact]
    public void Empty_body_is_rejected()
    {
        using var t = new TestDb();
        Assert.Throws<InvalidOperationException>(() => t.Add("   "));
    }

    [Fact]
    public void Oversized_body_is_rejected()
    {
        using var t = new TestDb();
        Assert.Throws<InvalidOperationException>(() => t.Add(new string('字', TextUtil.MaxBodyBytes / 3 + 10)));
    }

    [Fact]
    public void Update_changes_fields_and_tags()
    {
        using var t = new TestDb();
        var id = t.Add("旧内容", tags: "a b");
        var cat = t.Categories.Create("工作");
        t.Excerpts.Update(id, "新内容", "备注", cat, ["c"], "https://x");
        var e = t.Excerpts.Get(id)!;
        Assert.Equal("新内容", e.Body);
        Assert.Equal(cat, e.CategoryId);
        Assert.Equal(["c"], e.Tags);
        Assert.Equal(["c"], t.Excerpts.AllTags());
        Assert.Single(t.Search("新内容"));
        Assert.Empty(t.Search("旧内容"));
    }

    [Fact]
    public void Deleting_category_moves_excerpts_to_inbox()
    {
        using var t = new TestDb();
        var cat = t.Categories.Create("临时");
        var a = t.Add("一条", category: cat);
        var b = t.Add("两条", category: cat);
        t.Excerpts.MoveToTrash(b);
        t.Categories.Delete(cat);
        Assert.Equal(CategoryStore.InboxId, t.Excerpts.Get(a)!.CategoryId);
        Assert.Equal(CategoryStore.InboxId, t.Excerpts.Get(b)!.CategoryId);
        Assert.Single(t.Categories.List());
    }

    [Fact]
    public void Inbox_cannot_be_deleted_or_renamed()
    {
        using var t = new TestDb();
        Assert.Throws<InvalidOperationException>(() => t.Categories.Delete(CategoryStore.InboxId));
        Assert.Throws<InvalidOperationException>(() => t.Categories.Rename(CategoryStore.InboxId, "x"));
    }

    [Fact]
    public void Duplicate_category_name_is_rejected()
    {
        using var t = new TestDb();
        t.Categories.Create("Work");
        Assert.Throws<InvalidOperationException>(() => t.Categories.Create("work"));
    }

    [Fact]
    public void Saving_into_deleted_category_falls_back_to_inbox()
    {
        using var t = new TestDb();
        var cat = t.Categories.Create("会被删");
        t.Categories.Delete(cat);
        var id = t.Add("内容", category: cat);
        Assert.Equal(CategoryStore.InboxId, t.Excerpts.Get(id)!.CategoryId);
    }

    [Fact]
    public void Trash_restore_and_purge()
    {
        using var t = new TestDb();
        var id = t.Add("要删除的内容", tags: "孤儿标签");
        t.Excerpts.MoveToTrash(id);
        Assert.Empty(t.Search(""));
        Assert.Empty(t.Search("删除的内容"));
        Assert.Equal(1, t.Categories.TrashCount());

        t.Excerpts.Restore(id);
        Assert.Single(t.Search(""));

        t.Excerpts.MoveToTrash(id);
        Assert.Equal(1, t.Excerpts.EmptyTrash());
        Assert.Null(t.Excerpts.Get(id));
        Assert.Empty(t.Excerpts.AllTags());
        using var conn = t.Db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM excerpt_fts";
        Assert.Equal(0L, cmd.ExecuteScalar());
    }

    [Fact]
    public void Duplicate_detection_ignores_whitespace_and_newline_style()
    {
        using var t = new TestDb();
        var cat = t.Categories.Create("资料");
        var id = t.Add("a\r\nb", category: cat);
        var dup = t.Excerpts.FindDuplicate("  a\nb \n");
        Assert.NotNull(dup);
        Assert.Equal(id, dup!.Id);
        Assert.Equal("资料", dup.CategoryName);
        Assert.Null(t.Excerpts.FindDuplicate("a\r\nb", excludeId: id));
        t.Excerpts.MoveToTrash(id);
        Assert.Null(t.Excerpts.FindDuplicate("a\nb"));
    }

    [Fact]
    public void Failed_transaction_leaves_no_partial_rows()
    {
        using var t = new TestDb();
        using (var conn = t.Db.Open())
        {
            // 让写入 excerpt_tags 时失败，验证整条摘录被回滚
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TRIGGER fail_tags BEFORE INSERT ON excerpt_tags BEGIN SELECT RAISE(ABORT, 'boom'); END;";
            cmd.ExecuteNonQuery();
        }
        Assert.Throws<SqliteException>(() => t.Add("不应保存", tags: "x"));
        Assert.Equal(0, t.Categories.TotalCount());
        Assert.Empty(t.Excerpts.AllTags());
    }

    [Fact]
    public void Write_to_readonly_database_throws()
    {
        using var t = new TestDb();
        t.Add("先写一条");
        Database.ReleaseFileHandles();
        var path = t.Db.FilePath;
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            Assert.ThrowsAny<Exception>(() => t.Add("写不进去"));
        }
        finally
        {
            Database.ReleaseFileHandles();
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }
}
