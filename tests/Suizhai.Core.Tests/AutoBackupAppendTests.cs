using Suizhai.Core.Settings;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

public class AutoBackupAppendTests
{
    // ---------- 自动备份 ----------

    [Fact]
    public void Auto_backup_runs_once_per_day()
    {
        using var t = new TestDb();
        t.Add("内容");
        var backups = new BackupService(t.Db, Path.Combine(t.Dir, "backups"));
        var morning = new DateTime(2026, 11, 5, 9, 0, 0);

        Assert.True(backups.IsAutoBackupDue(morning));
        var first = backups.RunAutoBackupIfDue(morning, keep: 14);
        Assert.NotNull(first);
        Assert.Null(BackupService.Validate(first!));
        Assert.Equal(morning, backups.LastAutoBackupTime());

        // 同一天再跑不会重复备份，第二天会
        Assert.Null(backups.RunAutoBackupIfDue(morning.AddHours(10), keep: 14));
        Assert.NotNull(backups.RunAutoBackupIfDue(morning.AddDays(1), keep: 14));
        Assert.Equal(2, backups.AutoBackups().Count);
    }

    [Fact]
    public void Auto_backup_keeps_only_latest_and_never_touches_manual_backups()
    {
        using var t = new TestDb();
        t.Add("内容");
        var backups = new BackupService(t.Db, Path.Combine(t.Dir, "backups"));
        var manual = backups.CreateBackup();
        var safety = backups.CreateBackup(backups.DefaultBackupPath("恢复前自动备份"));

        var day = new DateTime(2026, 11, 1, 8, 30, 0);
        for (var i = 0; i < 5; i++) backups.RunAutoBackupIfDue(day.AddDays(i), keep: 3);

        var kept = backups.AutoBackups().Select(f => f.Name).ToList();
        Assert.Equal(3, kept.Count);
        Assert.StartsWith("自动备份-20261105", kept[0]);
        Assert.StartsWith("自动备份-20261103", kept[2]);
        Assert.True(File.Exists(manual));
        Assert.True(File.Exists(safety));
    }

    [Fact]
    public void Auto_backup_settings_default_on()
    {
        var s = new AppSettings();
        Assert.True(s.AutoBackupEnabled);
        Assert.Equal(14, s.AutoBackupKeep);
        Assert.Equal("Ctrl+Alt+F", s.SearchHotkey);
    }

    // ---------- 追加到上一条 ----------

    [Fact]
    public void Append_joins_with_blank_line_and_updates_search()
    {
        using var t = new TestDb();
        var cat = t.Categories.Create("读书");
        var id = t.Add("第一段", category: cat);

        var result = t.Excerpts.AppendBody(id, "  第二段落内容\r\n还有一行  ");
        Assert.Equal(AppendOutcome.Appended, result.Outcome);
        Assert.Equal("读书", result.CategoryName);

        var e = t.Excerpts.Get(id)!;
        Assert.Equal("第一段\n\n第二段落内容\n还有一行", e.Body);
        Assert.Equal([id], t.Search("第二段落"));
        // 内容变了，重复检测也要跟着变
        Assert.NotNull(t.Excerpts.FindDuplicate("第一段\n\n第二段落内容\n还有一行"));
        Assert.Null(t.Excerpts.FindDuplicate("第一段"));
    }

    [Fact]
    public void Append_keeps_existing_newline_style()
    {
        using var t = new TestDb();
        var id = t.Add("甲\r\n乙");
        t.Excerpts.AppendBody(id, "丙\n丁");
        Assert.Equal("甲\r\n乙\r\n\r\n丙\r\n丁", t.Excerpts.Get(id)!.Body);
    }

    [Fact]
    public void Append_skips_text_already_contained()
    {
        using var t = new TestDb();
        var id = t.Add("一二三四五");
        Assert.Equal(AppendOutcome.AlreadyContained, t.Excerpts.AppendBody(id, "三四").Outcome);
        Assert.Equal("一二三四五", t.Excerpts.Get(id)!.Body);
    }

    [Fact]
    public void Append_to_trashed_or_missing_excerpt_is_refused()
    {
        using var t = new TestDb();
        var id = t.Add("原文");
        t.Excerpts.MoveToTrash(id);
        Assert.Equal(AppendOutcome.Missing, t.Excerpts.AppendBody(id, "新内容").Outcome);
        Assert.Equal(AppendOutcome.Missing, t.Excerpts.AppendBody(9999, "新内容").Outcome);
        Assert.Equal("原文", t.Excerpts.Get(id)!.Body);
    }

    [Fact]
    public void Append_over_limit_is_refused()
    {
        using var t = new TestDb();
        var id = t.Add(new string('a', TextUtil.MaxBodyBytes - 10));
        Assert.Equal(AppendOutcome.TooLong, t.Excerpts.AppendBody(id, new string('b', 20)).Outcome);
    }

    // ---------- 快速搜索 ----------

    [Fact]
    public void Query_limit_returns_newest_first()
    {
        using var t = new TestDb();
        var ids = Enumerable.Range(1, 5).Select(i => t.Add($"条目 {i}")).ToList();
        var top = t.Excerpts.Query(new ExcerptFilter { Limit = 2 }).Select(e => e.Id).ToList();
        Assert.Equal([ids[4], ids[3]], top);
        Assert.Single(t.Excerpts.Query(new ExcerptFilter { Search = "条目 3", Limit = 2 }));
    }
}
