using System.Text;
using Suizhai.Core.Export;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

public class SyncMirrorTests
{
    static long Add(TestDb t, string body, string title = "", string url = "", string app = "Google Chrome", string process = "chrome", string note = "", string tags = "") =>
        t.Excerpts.Add(new ExcerptDraft
        {
            Body = body, Note = note, Tags = TextUtil.ParseTags(tags),
            Source = new ExcerptSource { App = app, Process = process, Title = title, Url = url },
        });

    static NotesSyncResult Sync(TestDb t, string folder) => NotesSync.Run(folder, t.Excerpts.AllWithSourceKeys());

    static string Read(string path) => File.ReadAllText(path, Encoding.UTF8);

    // ---------- 同步到笔记文件夹 ----------

    [Fact]
    public void Writes_one_file_per_source_plus_memos()
    {
        using var t = new TestDb();
        var folder = Path.Combine(t.Dir, "vault", "随摘");
        Add(t, "第一段", "好文章 - Google Chrome", "https://b.com/x", tags: "读书");
        Add(t, "第二段", "好文章 - Google Chrome", "https://b.com/x#p2", note: "值得再看");
        Add(t, "另一篇", "笔记.txt - 记事本", app: "记事本", process: "notepad");
        Add(t, "我的想法", app: "手动输入", process: "");

        var r = Sync(t, folder);
        Assert.Equal(3, r.Written);
        Assert.Equal(["好文章.md", "手动备忘.md", "笔记.txt.md"],
            Directory.GetFiles(folder, "*.md").Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(Path.Combine(folder, NotesSync.ManifestName)));

        var note = Read(Path.Combine(folder, "好文章.md"));
        Assert.StartsWith("---\ntitle: \"好文章\"\nsource: \"https://b.com/x#p2\"\napp: \"Google Chrome\"\ntags: [\"读书\"]\nexcerpts: 2\n", note);
        Assert.Contains("# 好文章\n", note);
        Assert.Contains("> 第一段\n", note);
        Assert.Contains("> 第二段\n\n**备注：**值得再看\n", note);
        Assert.True(note.IndexOf("第一段", StringComparison.Ordinal) < note.IndexOf("第二段", StringComparison.Ordinal));
        Assert.Contains("> 我的想法", Read(Path.Combine(folder, "手动备忘.md")));
    }

    [Fact]
    public void Second_run_only_rewrites_changed_notes()
    {
        using var t = new TestDb();
        var folder = Path.Combine(t.Dir, "notes");
        var a = Add(t, "一", "甲文章", "https://a.com/1");
        Add(t, "二", "乙文章", "https://a.com/2");
        Sync(t, folder);

        var again = Sync(t, folder);
        Assert.Equal((0, 2), (again.Written, again.Unchanged));

        t.Excerpts.SetStarred(a, true);
        var changed = Sync(t, folder);
        Assert.Equal((1, 1), (changed.Written, changed.Unchanged));
        Assert.Contains("★ 星标", Read(Path.Combine(folder, "甲文章.md")));
    }

    [Fact]
    public void Never_overwrites_files_it_did_not_write_or_that_user_edited()
    {
        using var t = new TestDb();
        var folder = Path.Combine(t.Dir, "notes");
        Directory.CreateDirectory(folder);
        // 用户自己的同名笔记
        File.WriteAllText(Path.Combine(folder, "甲文章.md"), "我自己的笔记");
        var a = Add(t, "一", "甲文章", "https://a.com/1");

        Sync(t, folder);
        Assert.Equal("我自己的笔记", Read(Path.Combine(folder, "甲文章.md")));
        var ours = Path.Combine(folder, "甲文章 (2).md");
        Assert.Contains("> 一", Read(ours));

        // 用户在笔记软件里改了随摘生成的文件：之后不再覆盖
        File.AppendAllText(ours, "\n我加的批注\n");
        t.Excerpts.Update(a, "一（改过）", "", CategoryStore.InboxId, [], "https://a.com/1");
        var r = Sync(t, folder);
        Assert.Equal(["甲文章 (2).md"], r.SkippedModified);
        Assert.Contains("我加的批注", Read(ours));
        Assert.DoesNotContain("改过", Read(ours));

        // 删掉之后会重新生成最新内容
        File.Delete(ours);
        Sync(t, folder);
        Assert.Contains("一（改过）", Read(ours));
    }

    [Fact]
    public void Deletes_unmodified_note_when_source_is_gone_but_keeps_edited_one()
    {
        using var t = new TestDb();
        var folder = Path.Combine(t.Dir, "notes");
        var a = Add(t, "一", "甲文章", "https://a.com/1");
        var b = Add(t, "二", "乙文章", "https://a.com/2");
        Sync(t, folder);
        File.AppendAllText(Path.Combine(folder, "乙文章.md"), "批注");

        t.Excerpts.MoveToTrash(a);
        t.Excerpts.MoveToTrash(b);
        var r = Sync(t, folder);
        Assert.Equal(1, r.Deleted);
        Assert.False(File.Exists(Path.Combine(folder, "甲文章.md")));
        Assert.True(File.Exists(Path.Combine(folder, "乙文章.md")));

        // 之后恢复，乙文章已不再跟踪，所以生成新文件而不是覆盖用户改过的
        t.Excerpts.Restore(b);
        Sync(t, folder);
        Assert.Contains("批注", Read(Path.Combine(folder, "乙文章.md")));
        Assert.True(File.Exists(Path.Combine(folder, "乙文章 (2).md")));
    }

    [Fact]
    public void Line_ending_changes_by_other_tools_do_not_count_as_edits()
    {
        using var t = new TestDb();
        var folder = Path.Combine(t.Dir, "notes");
        Add(t, "一\n二", "甲文章", "https://a.com/1");
        Sync(t, folder);
        var path = Path.Combine(folder, "甲文章.md");
        File.WriteAllText(path, Read(path).Replace("\n", "\r\n"));

        var r = Sync(t, folder);
        Assert.Empty(r.SkippedModified);
        Assert.Equal(1, r.Unchanged);
    }

    [Fact]
    public void Unsafe_title_characters_become_valid_file_names()
    {
        using var t = new TestDb();
        var folder = Path.Combine(t.Dir, "notes");
        Add(t, "一", "C# 入门: 第[1]章 | 基础?", "https://a.com/1");
        Sync(t, folder);
        var name = Path.GetFileName(Assert.Single(Directory.GetFiles(folder, "*.md")));
        Assert.DoesNotContain(name, c => "#[]|?:".Contains(c));
    }

    // ---------- 第二备份位置 ----------

    [Fact]
    public void Mirror_copies_latest_auto_backup_once_and_prunes_only_auto_backups()
    {
        using var t = new TestDb();
        t.Add("内容");
        var backups = new BackupService(t.Db, Path.Combine(t.Dir, "backups"));
        var mirror = Path.Combine(t.Dir, "usb", "随摘备份");

        Assert.Null(backups.MirrorLatestAutoBackup(mirror, keep: 2));   // 还没有自动备份

        var day = new DateTime(2026, 11, 1, 8, 0, 0);
        Directory.CreateDirectory(mirror);
        File.WriteAllText(Path.Combine(mirror, "我的文件.db"), "别动");
        for (var i = 0; i < 4; i++)
        {
            backups.RunAutoBackupIfDue(day.AddDays(i), keep: 14);
            Assert.NotNull(backups.MirrorLatestAutoBackup(mirror, keep: 2));
        }
        // 同一份不重复复制
        Assert.Null(backups.MirrorLatestAutoBackup(mirror, keep: 2));

        var names = BackupService.MirrorAutoBackups(mirror).Select(f => f.Name).ToList();
        Assert.Equal(["自动备份-20261104-080000.zip", "自动备份-20261103-080000.zip"], names);
        Assert.Null(BackupService.Validate(Path.Combine(mirror, names[0])));
        Assert.True(File.Exists(Path.Combine(mirror, "我的文件.db")));
        Assert.Empty(Directory.GetFiles(mirror, "*.tmp"));
    }

    [Fact]
    public void Mirror_rejects_local_backup_folder()
    {
        using var t = new TestDb();
        t.Add("内容");
        var backups = new BackupService(t.Db, Path.Combine(t.Dir, "backups"));
        backups.RunAutoBackupIfDue(new DateTime(2026, 11, 1, 8, 0, 0), keep: 14);
        Assert.Throws<InvalidOperationException>(() => backups.MirrorLatestAutoBackup(backups.BackupDirectory, keep: 2));
    }
}
