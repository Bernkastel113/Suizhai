using Microsoft.Data.Sqlite;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Import;

/// <summary>导入预览：一共几条、几条和库里已有的重复（会跳过）、几条超过 1 MB。</summary>
public sealed record ImportPreview(IReadOnlyList<ImportItem> Items, int Duplicates, int TooLong)
{
    public int New => Items.Count - Duplicates - TooLong;
}

public sealed record ImportResult(IReadOnlyList<long> Added, int Skipped, IReadOnlyList<string> Problems);

/// <summary>读取要导入的内容、预览去重统计、写进摘录库。</summary>
public static class ImportService
{
    /// <summary>读一个文件或文件夹。tempFolder：解压随摘备份里的图片用（调用方用完删除）。</summary>
    public static List<ImportItem> Read(string path, ImportFormat format, TextSplit split, string tempFolder)
    {
        if (format == ImportFormat.Suizhai) return SuizhaiImport.Read(path, tempFolder);
        if (Directory.Exists(path))
        {
            // 文件夹：里面所有的 .md、.txt（包括子文件夹），按路径排序
            return Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories)
                .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".md" or ".markdown" or ".txt")
                .Where(f => !Path.GetFileName(f).StartsWith('.'))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Take(2000)
                .SelectMany(f => TextSplitter.Parse(ImportDetector.ReadText(f), Path.GetFileNameWithoutExtension(f), split))
                .ToList();
        }
        var text = ImportDetector.ReadText(path);
        return format switch
        {
            ImportFormat.Kindle => KindleClippings.Parse(text),
            ImportFormat.WeRead => WeReadNotes.Parse(text),
            ImportFormat.Csv => CsvImport.Parse(text),
            _ => TextSplitter.Parse(text, Path.GetFileNameWithoutExtension(path), split),
        };
    }

    /// <summary>标出重复（库里已有同样的正文，或者这一批里前面已经有一条一样的）和过长的。</summary>
    public static ImportPreview Preview(ExcerptStore store, IReadOnlyList<ImportItem> items)
    {
        var seen = new HashSet<string>();
        int duplicates = 0, tooLong = 0;
        foreach (var item in items)
        {
            if (TextUtil.ExceedsLimit(item.Body) || TextUtil.ExceedsLimit(item.Translation))
            {
                tooLong++;
                continue;
            }
            // 只有图片的（正文为空）不按正文去重
            var hash = TextUtil.ContentHash(item.Body);
            item.IsDuplicate = item.Body.Trim().Length > 0 && (!seen.Add(hash) || store.FindDuplicate(item.Body) is not null);
            if (item.IsDuplicate) duplicates++;
        }
        return new ImportPreview(items, duplicates, tooLong);
    }

    /// <summary>
    /// 写进摘录库：跳过重复和过长的；有分类名的放进同名分类（没有就新建），其余放进 defaultCategory。
    /// 保留原来的保存时间、星标、颜色、标签；图片复制进附件文件夹。
    /// </summary>
    public static ImportResult Import(ExcerptStore excerpts, CategoryStore categories, AttachmentStore? attachments,
        ImportPreview preview, long defaultCategory, string captureMethod)
    {
        var added = new List<long>();
        var problems = new List<string>();
        var skipped = 0;
        var categoryIds = categories.List().GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        foreach (var item in preview.Items)
        {
            if (item.IsDuplicate || TextUtil.ExceedsLimit(item.Body) || TextUtil.ExceedsLimit(item.Translation) ||
                item.Body.Trim().Length == 0 && item.Images.Count == 0)
            {
                skipped++;
                continue;
            }
            var category = defaultCategory;
            if (item.Category is { Length: > 0 } name)
            {
                if (!categoryIds.TryGetValue(name, out category))
                {
                    try { category = categoryIds[name] = categories.Create(name.Length > 50 ? name[..50] : name); }
                    catch (InvalidOperationException) { category = defaultCategory; }
                }
            }
            try
            {
                var files = new List<AttachmentFile>();
                if (attachments is not null)
                    foreach (var image in item.Images.Where(File.Exists))
                    {
                        var name2 = Path.GetFileName(image);
                        var kind = AttachmentStore.KindOf(name2);
                        if (!AttachmentStore.Kinds.Contains(kind)) continue;
                        var file = attachments.Save(File.ReadAllBytes(image), kind, 0, 0);
                        files.Add(file);
                    }
                if (item.Body.Trim().Length == 0 && files.Count == 0)
                {
                    skipped++;
                    continue;
                }
                added.Add(excerpts.Add(new ExcerptDraft
                {
                    Body = item.Body, Translation = item.Translation, Note = item.Note,
                    CategoryId = category, Tags = item.Tags, CreatedAt = item.CreatedAt,
                    Starred = item.Starred, ColorLabel = item.ColorLabel, Attachments = files,
                    Source = new ExcerptSource { App = item.App, Title = item.Title, Url = item.Url, CaptureMethod = captureMethod },
                }));
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or SqliteException)
            {
                problems.Add($"{TextUtil.Preview(item.Body, 20)}：{ex.Message}");
            }
        }
        return new ImportResult(added, skipped, problems);
    }
}

/// <summary>另一个随摘的数据库（suizhai.db）或备份（.zip / 旧的 .db）：没有删除的摘录，连同分类、标签、星标、颜色、图片。</summary>
public static class SuizhaiImport
{
    public static List<ImportItem> Read(string path, string tempFolder)
    {
        if (BackupService.Validate(path) is { } problem) throw new InvalidOperationException(problem);
        string? dbPath = null;
        string? imageFolder;
        var extractedTempDb = false;
        try
        {
            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(tempFolder);
                dbPath = BackupService.ExtractDatabase(path) ?? throw new InvalidOperationException("这个文件不是随摘的备份。");
                extractedTempDb = true;
                // 图片：zip 里的，或者备份旁边共用文件夹里的，先解压到临时文件夹
                var staging = new AttachmentStore(new Database(dbPath), Path.Combine(tempFolder, "images"));
                BackupService.CopyAttachmentsFromBackup(path, staging, out _);
                imageFolder = staging.Directory;
            }
            else
            {
                dbPath = path;
                // 数据文件夹里的 suizhai.db：图片在旁边的 attachments 里
                imageFolder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "attachments");
            }

            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            conn.Open();
            var version = Migrations.CurrentVersion(conn);
            var hasStar = version >= 2;
            var hasV4 = version >= 4;
            using var cmd = conn.Command($"""
                SELECT e.id, e.body, e.note, c.name, e.source_app, e.source_title, e.source_url, e.created_at,
                       (SELECT group_concat(t.name, char(31)) FROM excerpt_tags et JOIN tags t ON t.id = et.tag_id WHERE et.excerpt_id = e.id),
                       {(hasStar ? "e.starred_at IS NOT NULL" : "0")}, {(hasV4 ? "e.color_label" : "NULL")},
                       {(hasV4 ? "(SELECT group_concat(a.hash || '.' || a.kind, char(31)) FROM attachments a WHERE a.excerpt_id = e.id)" : "NULL")},
                       {(version >= 5 ? "e.translation" : "''")}
                FROM excerpts e JOIN categories c ON c.id = e.category_id
                WHERE e.deleted_at IS NULL ORDER BY e.created_at, e.id
                """, null);
            using var r = cmd.ExecuteReader();
            var items = new List<ImportItem>();
            while (r.Read())
            {
                var category = r.GetString(3);
                items.Add(new ImportItem
                {
                    Body = r.GetString(1),
                    Translation = r.GetString(12),
                    Note = r.GetString(2),
                    Category = category == "收件箱" ? null : category,
                    App = r.GetString(4),
                    Title = r.GetString(5),
                    Url = r.GetString(6),
                    CreatedAt = Database.FromDb(r.GetString(7)),
                    Tags = r.IsDBNull(8) ? [] : r.GetString(8).Split('\u001f'),
                    Starred = r.GetInt64(9) != 0,
                    ColorLabel = r.IsDBNull(10) ? null : r.GetInt32(10),
                    Images = r.IsDBNull(11) || imageFolder is null ? [] : r.GetString(11).Split('\u001f')
                        .Where(AttachmentStore.IsValidFileName)
                        .Select(f => AttachmentStore.SafeCombine(imageFolder, f)).ToList(),
                });
            }
            return items;
        }
        finally
        {
            if (extractedTempDb && dbPath is not null)
            {
                try { File.Delete(dbPath); } catch (IOException) { }
            }
        }
    }
}
