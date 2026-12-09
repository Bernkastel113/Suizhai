using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;
using Suizhai.Core;
using Suizhai.Core.Export;
using Suizhai.Core.Import;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

public class Stage1SecurityAndReliabilityTests
{
    static readonly byte[] SamplePng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
    static readonly IReadOnlyDictionary<long, IReadOnlyList<string>> NoImages = new Dictionary<long, IReadOnlyList<string>>();

    static void Exec(SqliteConnection conn, string sql, params (string Name, object Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        cmd.ExecuteNonQuery();
    }

    static Excerpt MakeExcerpt(string url) => new()
    {
        Id = 1, Body = "测试正文", CategoryId = 1, CategoryName = "收件箱",
        SourceUrl = url, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
    };

    [Fact]
    public void AttachmentStoreRejectsPathTraversalAndNonHashNames()
    {
        using var t = new TestDb();
        var store = new AttachmentStore(t.Db, Path.Combine(t.Dir, "attachments"));

        Assert.False(AttachmentStore.IsValidFileName(@"..\..\evil.png"));
        Assert.False(AttachmentStore.IsValidFileName(@"C:\Windows\evil.png"));
        Assert.False(AttachmentStore.IsValidFileName("short.png"));
        Assert.False(AttachmentStore.IsValidFileName(new string('a', 64) + ".exe"));
        Assert.True(AttachmentStore.IsValidFileName(new string('a', 64) + ".png"));

        Assert.Throws<InvalidDataException>(() => store.PathOf(@"..\..\evil.png"));
        Assert.Throws<InvalidDataException>(() => store.Import("dummy", @"..\evil.png"));
    }

    [Fact]
    public void BackupRejectsZipSlipInManifestAndAttachments()
    {
        using var t = new TestDb();
        t.Excerpts.Add(new ExcerptDraft { Body = "正常摘录" });
        var backups = new BackupService(t.Db, Path.Combine(t.Dir, "backups"), Path.Combine(t.Dir, "attachments"));
        var validZip = backups.CreateBackup();

        // 篡改 backup.json 注入路径穿越文件名
        var evilZip = Path.Combine(t.Dir, "evil.zip");
        File.Copy(validZip, evilZip);
        using (var zip = ZipFile.Open(evilZip, ZipArchiveMode.Update))
        {
            zip.GetEntry("backup.json")?.Delete();
            using (var w = new StreamWriter(zip.CreateEntry("backup.json").Open(), new UTF8Encoding(false)))
                w.Write("""{"Format":2,"Created":"2026-01-01","Embedded":true,"Attachments":["..\\escaped.png"]}""");
            using (var s = zip.CreateEntry("attachments/..\\escaped.png").Open())
                s.Write(SamplePng);
        }

        Assert.NotNull(BackupService.Validate(evilZip));
        var targetStore = new AttachmentStore(t.Db, Path.Combine(t.Dir, "target-attachments"));
        Assert.Throws<InvalidDataException>(() => BackupService.CopyAttachmentsFromBackup(evilZip, targetStore, out _));
        Assert.False(File.Exists(Path.Combine(t.Dir, "escaped.png")));
    }

    [Fact]
    public void SuizhaiImportIgnoresTraversalAttachmentNames()
    {
        using var src = new TestDb();
        var secret = Path.Combine(src.Dir, "secret.png");
        File.WriteAllBytes(secret, SamplePng);
        var id = src.Excerpts.Add(new ExcerptDraft { Body = "来自外部库的摘录" });
        using (var conn = src.Db.Open())
        {
            Exec(conn,
                "INSERT INTO attachments (excerpt_id, hash, kind, width, height, created_at) VALUES ($e, $h, 'png', 1, 1, $t)",
                ("$e", id), ("$h", @"..\secret"), ("$t", DateTime.UtcNow.ToString("O")));
        }

        var items = SuizhaiImport.Read(src.Db.FilePath, Path.Combine(src.Dir, "tmp"));
        var item = Assert.Single(items);
        Assert.Empty(item.Images);
    }

    [Fact]
    public void HtmlExportRejectsUnsafeSourceUrlSchemes()
    {
        var html = Exporters.Html("标题", new ExportSet([MakeExcerpt("javascript:alert(1)")], NoImages), DateTime.UtcNow);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);

        var dataHtml = Exporters.Html("标题", new ExportSet([MakeExcerpt("data:text/html,<script>alert(1)</script>")], NoImages), DateTime.UtcNow);
        Assert.DoesNotContain("data:text/html", dataHtml, StringComparison.OrdinalIgnoreCase);

        var safeHtml = Exporters.Html("标题", new ExportSet([MakeExcerpt("https://example.org/article")], NoImages), DateTime.UtcNow);
        Assert.Contains("href=\"https://example.org/article\"", safeHtml);
    }

    [Fact]
    public void NotesSyncIgnoresManifestPathTraversal()
    {
        using var t = new TestDb();
        var syncDir = Path.Combine(t.Dir, "vault");
        Directory.CreateDirectory(syncDir);
        var outsideFile = Path.Combine(t.Dir, "important.md");
        const string originalOutside = "不要动我";
        File.WriteAllText(outsideFile, originalOutside, Encoding.UTF8);

        // 构造带路径穿越和非 .md 扩展名（含 manifest 自身与同目录非笔记文件）的恶意 .suizhai-sync.json
        var nonMdFile = Path.Combine(syncDir, "keep.txt");
        File.WriteAllText(nonMdFile, originalOutside, Encoding.UTF8);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(originalOutside)));
        File.WriteAllText(Path.Combine(syncDir, NotesSync.ManifestName),
            "{\"Version\":1,\"Files\":{\"s:gone\":{\"File\":\"..\\\\important.md\",\"Hash\":\"" + hash + "\"},\"s:txt\":{\"File\":\"keep.txt\",\"Hash\":\"" + hash + "\"},\"memo\":{\"File\":\"..\\\\important.md\",\"Hash\":\"" + hash + "\"}}}",
            Encoding.UTF8);

        var id = t.Excerpts.Add(new ExcerptDraft { Body = "普通备忘" });
        var excerpt = t.Excerpts.Get(id)!;
        NotesSync.Run(syncDir, [("", excerpt)]);

        // 外部文件与同目录非 .md 文件既未被删除也未被覆写
        Assert.True(File.Exists(outsideFile));
        Assert.Equal(originalOutside, File.ReadAllText(outsideFile, Encoding.UTF8));
        Assert.True(File.Exists(nonMdFile));
        Assert.Equal(originalOutside, File.ReadAllText(nonMdFile, Encoding.UTF8));
    }

    [Fact]
    public void DeletePermanentlyDoesNotDesyncFtsForNonTrashedExcerpt()
    {
        using var t = new TestDb();
        var id = t.Excerpts.Add(new ExcerptDraft { Body = "独特的全文检索关键词示例内容" });

        // 对未进回收站的摘录调用 DeletePermanently 不应删掉 FTS
        t.Excerpts.DeletePermanently(id);

        Assert.NotNull(t.Excerpts.Get(id));
        var hits = t.Excerpts.Query(new ExcerptFilter { Search = "全文检索关键词" });
        Assert.Single(hits, e => e.Id == id);

        // 验证 RebuildFts 能修复已损坏的 FTS
        using (var conn = t.Db.Open()) Exec(conn, "DELETE FROM excerpt_fts");
        Assert.Empty(t.Excerpts.Query(new ExcerptFilter { Search = "全文检索关键词" }));
        t.Excerpts.RebuildFts();
        Assert.Single(t.Excerpts.Query(new ExcerptFilter { Search = "全文检索关键词" }), e => e.Id == id);
    }

    [Fact]
    public void BackupValidateRejectsVersionZeroAndIncompleteSchema()
    {
        using var t = new TestDb();
        var fakeDb = Path.Combine(t.Dir, "v0.db");
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fakeDb, Pooling = false }.ToString()))
        {
            conn.Open();
            Exec(conn, "CREATE TABLE excerpts (id INTEGER PRIMARY KEY); CREATE TABLE categories (id INTEGER PRIMARY KEY); CREATE TABLE excerpt_fts (body TEXT);");
        }
        Assert.NotNull(BackupService.Validate(fakeDb));

        var missingTablesDb = Path.Combine(t.Dir, "missing.db");
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = missingTablesDb, Pooling = false }.ToString()))
        {
            conn.Open();
            Exec(conn, "CREATE TABLE excerpts (id INTEGER PRIMARY KEY); PRAGMA user_version = 1;");
        }
        Assert.NotNull(BackupService.Validate(missingTablesDb));
    }

    [Fact]
    public void AttachmentSaveReuseAndRemoveRefreshTimestampAgainstOrphanCleanup()
    {
        using var t = new TestDb();
        var store = new AttachmentStore(t.Db, Path.Combine(t.Dir, "attachments"));

        // 1. 已有超过 1 小时的孤儿文件被 Save 复用后，不应被 CleanupOrphans 立刻删掉
        var saved = store.Save(SamplePng, "png", 10, 10);
        var path = store.PathOf(saved.FileName);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-3));

        store.Save(SamplePng, "png", 10, 10);
        Assert.Equal(0, store.CleanupOrphans());
        Assert.True(File.Exists(path));

        // 2. 已有超过 1 小时的附件被 Remove（待撤销）后，应刷新时间，不被 CleanupOrphans 立刻删掉
        var id = t.Excerpts.Add(new ExcerptDraft { Body = "带图摘录" });
        var att = store.AddTo(id, saved);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-3));

        store.Remove(att.Id);
        Assert.Equal(0, store.CleanupOrphans());
        Assert.True(File.Exists(path));
    }
}
