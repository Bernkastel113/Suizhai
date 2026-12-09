using Suizhai.Core.Diagnostics;
using Suizhai.Core.Export;
using Suizhai.Core.Settings;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

public class ExportBackupTests
{
    [Fact]
    public void Markdown_contains_all_fields()
    {
        using var t = new TestDb();
        var cat = t.Categories.Create("读书");
        t.Excerpts.Add(new ExcerptDraft
        {
            Body = "第一行\n\n第三行",
            Note = "备注内容",
            CategoryId = cat,
            Tags = ["好句"],
            Source = new ExcerptSource { App = "Edge", Title = "书评", Url = "https://example.com" },
        });
        var md = MarkdownExporter.FormatMany("读书", t.Excerpts.QueryFull(new ExcerptFilter { CategoryId = cat }), DateTime.UtcNow);
        Assert.Contains("# 随摘导出：读书", md);
        Assert.Contains("> 第一行", md);
        Assert.Contains("\n>\n", md.Replace("\r\n", "\n"));
        Assert.Contains("> 第三行", md);
        Assert.Contains("备注内容", md);
        Assert.Contains("- 标签：好句", md);
        Assert.Contains("- 来源：Edge — 书评", md);
        Assert.Contains("<https://example.com>", md);
        Assert.Contains("共 1 条", md);
    }

    [Fact]
    public void Export_never_overwrites_existing_file()
    {
        using var t = new TestDb();
        t.Add("x");
        var items = t.Excerpts.QueryFull(new ExcerptFilter());
        var at = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var dir = Path.Combine(t.Dir, "export");
        var p1 = MarkdownExporter.WriteFile(dir, "全部", items, at);
        var p2 = MarkdownExporter.WriteFile(dir, "全部", items, at);
        Assert.NotEqual(p1, p2);
        Assert.True(File.Exists(p1));
        Assert.True(File.Exists(p2));
        Assert.EndsWith("(2).md", p2);
    }

    [Fact]
    public void Export_file_name_strips_invalid_characters()
    {
        Assert.Equal("a_b_c", MarkdownExporter.SafeFileName("a/b:c"));
        Assert.Equal("未命名", MarkdownExporter.SafeFileName("..."));
    }

    [Fact]
    public void Backup_and_restore_round_trip()
    {
        using var t = new TestDb();
        var keep = t.Add("备份前的内容", tags: "t1");
        var backups = new BackupService(t.Db, Path.Combine(t.Dir, "backups"));
        var backupPath = backups.CreateBackup();
        Assert.Null(BackupService.Validate(backupPath));

        t.Add("备份后新增");
        t.Excerpts.MoveToTrash(keep);

        var safety = backups.Restore(backupPath);
        Assert.True(File.Exists(safety));
        var all = t.Excerpts.Query(new ExcerptFilter());
        Assert.Single(all);
        Assert.Equal(keep, all[0].Id);
        Assert.Single(t.Search("备份前"));

        // 恢复前的自动备份里应该有两条
        Assert.Null(BackupService.Validate(safety));
    }

    [Fact]
    public void Validate_rejects_non_database_file()
    {
        using var t = new TestDb();
        var junk = Path.Combine(t.Dir, "junk.db");
        File.WriteAllText(junk, "not a database");
        Assert.NotNull(BackupService.Validate(junk));
        Assert.NotNull(BackupService.Validate(Path.Combine(t.Dir, "missing.db")));
    }

    [Fact]
    public void Diagnostic_log_writes_single_lines_and_rotates()
    {
        using var t = new TestDb();
        var log = new DiagnosticLog(Path.Combine(t.Dir, "logs"), maxBytes: 200);
        for (var i = 0; i < 20; i++) log.Capture("notepad", "uia", "ok\nsecond", i);
        var text = log.ReadAll();
        Assert.DoesNotContain("ok\nsecond", text);
        Assert.True(new FileInfo(log.FilePath).Length < 400);
        log.Clear();
        Assert.Equal("", log.ReadAll());
    }

    [Fact]
    public void Sync_folder_detection()
    {
        Assert.Equal("OneDrive", DataLocation.DetectSyncService(@"C:\Users\x\OneDrive\工具\随摘"));
        Assert.Equal("坚果云", DataLocation.DetectSyncService(@"D:\Nutstore\随摘"));
        Assert.Equal("百度网盘", DataLocation.DetectSyncService(@"D:\BaiduSyncdisk\a"));
        Assert.Null(DataLocation.DetectSyncService(@"D:\工具\随摘"));
    }

    [Fact]
    public void Settings_round_trip()
    {
        using var t = new TestDb();
        var path = Path.Combine(t.Dir, "settings.json");
        new AppSettings { CaptureHotkey = "Ctrl+Shift+X", TrayTipShown = true }.Save(path);
        var loaded = AppSettings.Load(path);
        Assert.Equal("Ctrl+Shift+X", loaded.CaptureHotkey);
        Assert.True(loaded.TrayTipShown);
        File.WriteAllText(path, "{ broken");
        Assert.Equal("Ctrl+Alt+S", AppSettings.Load(path).CaptureHotkey);
    }

    [Fact]
    public void Tag_parsing_and_truncation()
    {
        Assert.Equal(["a", "标签", "c"], TextUtil.ParseTags("#a，标签; c  A"));
        var big = new string('a', TextUtil.MaxBodyBytes - 1) + "😀😀";
        var cut = TextUtil.TruncateToLimit(big);
        Assert.False(TextUtil.ExceedsLimit(cut));
        Assert.False(char.IsHighSurrogate(cut[^1]));
    }
}
