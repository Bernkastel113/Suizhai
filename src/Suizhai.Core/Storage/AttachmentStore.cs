using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Suizhai.Core.Storage;

/// <summary>保存好的图片文件：按内容哈希命名，同一张图只存一份。</summary>
public sealed record AttachmentFile(string Hash, string Kind, int Width, int Height)
{
    public string FileName => $"{Hash}.{Kind}";
}

/// <summary>摘录上的一张图片。</summary>
public sealed record Attachment(long Id, long ExcerptId, string Hash, string Kind, int Width, int Height, DateTime CreatedAt)
{
    public string FileName => $"{Hash}.{Kind}";
    public AttachmentFile File => new(Hash, Kind, Width, Height);
}

/// <summary>
/// 图片附件：文件放在 data\attachments 里，文件名是内容的 SHA-256（同一张图只存一份），
/// 数据库 attachments 表记录它属于哪条摘录。删除摘录时表里的记录跟着删掉，
/// 没有任何摘录再用的文件由 <see cref="CleanupOrphans"/> 清理（每天自动备份之后）。
/// </summary>
public sealed class AttachmentStore(Database db, string directory)
{
    public string Directory { get; } = Path.GetFullPath(directory);

    /// <summary>支持的图片类型（扩展名）。</summary>
    public static readonly string[] Kinds = ["png", "jpg", "gif", "bmp", "webp"];

    public static string KindOf(string fileName)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        return ext == "jpeg" ? "jpg" : ext;
    }

    /// <summary>校验附件文件名是否严格满足 "64 位小写十六进制哈希.受支持图片扩展名"，杜绝路径穿越。</summary>
    public static bool IsValidFileName(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName) || fileName.Length < 66) return false;
        if (fileName.IndexOfAny(['/', '\\', ':', '\0']) >= 0) return false;
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)) return false;
        if (fileName[64] != '.') return false;
        for (var i = 0; i < 64; i++)
        {
            var c = fileName[i];
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f'))) return false;
        }
        return Kinds.Contains(fileName[65..]);
    }

    /// <summary>安全拼接目录内路径，拒绝越出根目录的相对或绝对路径。</summary>
    public static string SafeCombine(string directory, string fileName)
    {
        if (!IsValidFileName(fileName))
            throw new InvalidDataException($"非法的附件文件名：{fileName}");
        var root = Path.GetFullPath(directory);
        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, fileName));
        if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"附件路径越界：{fileName}");
        return full;
    }

    public string PathOf(string fileName) => SafeCombine(Directory, fileName);

    public string PathOf(Attachment a) => PathOf(a.FileName);

    public static string HashOf(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    static void Touch(string path)
    {
        try { if (System.IO.File.Exists(path)) System.IO.File.SetLastWriteTimeUtc(path, DateTime.UtcNow); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void TryDeleteTemp(string path)
    {
        try { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>把图片写进附件文件夹（已经有同样的就不再写），返回文件信息。还没有和摘录关联。</summary>
    public AttachmentFile Save(byte[] data, string kind, int width, int height)
    {
        kind = kind.ToLowerInvariant();
        if (!Kinds.Contains(kind)) throw new InvalidOperationException($"不支持的图片类型：{kind}");
        if (data.Length == 0) throw new InvalidOperationException("图片是空的。");
        var file = new AttachmentFile(HashOf(data), kind, width, height);
        var path = PathOf(file.FileName);
        if (!System.IO.File.Exists(path))
        {
            System.IO.Directory.CreateDirectory(Directory);
            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                System.IO.File.WriteAllBytes(temp, data);
                System.IO.File.Move(temp, path, overwrite: true);
            }
            catch
            {
                TryDeleteTemp(temp);
                throw;
            }
        }
        else
        {
            // 复用已有文件时刷新时间，防止刚重新关联前的孤儿清理误删
            Touch(path);
        }
        return file;
    }

    internal static void TouchFile(string path) => Touch(path);

    /// <summary>把附件文件夹外面的一个文件（备份、另一个随摘的数据）复制进来，已经有了就跳过。返回是否复制了。</summary>
    public bool Import(string sourcePath, string fileName)
    {
        var target = PathOf(fileName);
        if (System.IO.File.Exists(target))
        {
            Touch(target);
            return false;
        }
        System.IO.Directory.CreateDirectory(Directory);
        var temp = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            System.IO.File.Copy(sourcePath, temp, overwrite: true);
            System.IO.File.Move(temp, target, overwrite: true);
            // File.Copy 在 Windows 下会保留源文件旧修改时间，必须刷新为当前时间防止在入库前被孤儿清理误删
            Touch(target);
            return true;
        }
        catch
        {
            TryDeleteTemp(temp);
            throw;
        }
    }

    public Attachment AddTo(long excerptId, AttachmentFile file)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var a = Insert(conn, tx, excerptId, file, DateTime.UtcNow);
        tx.Commit();
        return a;
    }

    internal static Attachment Insert(SqliteConnection conn, SqliteTransaction tx, long excerptId, AttachmentFile file, DateTime createdUtc)
    {
        var id = Convert.ToInt64(conn.Scalar(tx, """
            INSERT INTO attachments (excerpt_id, hash, kind, width, height, created_at)
            VALUES ($e, $h, $k, $w, $ht, $now) RETURNING id
            """, ("$e", excerptId), ("$h", file.Hash), ("$k", file.Kind), ("$w", file.Width), ("$ht", file.Height),
            ("$now", Database.ToDb(createdUtc))));
        return new Attachment(id, excerptId, file.Hash, file.Kind, file.Width, file.Height, createdUtc);
    }

    public IReadOnlyList<Attachment> ForExcerpt(long excerptId)
    {
        using var conn = db.Open();
        using var cmd = conn.Command("""
            SELECT id, excerpt_id, hash, kind, IFNULL(width, 0), IFNULL(height, 0), created_at FROM attachments
            WHERE excerpt_id = $e ORDER BY id
            """, null, ("$e", excerptId));
        return ReadAll(cmd);
    }

    /// <summary>全部附件（导出、同步用）。</summary>
    public IReadOnlyList<Attachment> All()
    {
        using var conn = db.Open();
        using var cmd = conn.Command("SELECT id, excerpt_id, hash, kind, IFNULL(width, 0), IFNULL(height, 0), created_at FROM attachments ORDER BY id", null);
        return ReadAll(cmd);
    }

    static List<Attachment> ReadAll(SqliteCommand cmd)
    {
        using var r = cmd.ExecuteReader();
        var list = new List<Attachment>();
        while (r.Read())
            list.Add(new Attachment(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5),
                Database.FromDb(r.GetString(6))));
        return list;
    }

    /// <summary>从摘录上去掉一张图（文件留着，撤销时还能用），返回被去掉的那条记录。</summary>
    public Attachment? Remove(long attachmentId)
    {
        using var conn = db.Open();
        using var cmd = conn.Command("""
            SELECT id, excerpt_id, hash, kind, IFNULL(width, 0), IFNULL(height, 0), created_at FROM attachments WHERE id = $id
            """, null, ("$id", attachmentId));
        var found = ReadAll(cmd).FirstOrDefault();
        if (found is null) return null;
        conn.Execute("DELETE FROM attachments WHERE id = $id", ("$id", attachmentId));
        // 刷新保留文件的修改时间，避免撤销前被孤儿清理误删
        if (IsValidFileName(found.FileName)) Touch(PathOf(found));
        return found;
    }

    /// <summary>撤销"去掉图片"：按原来的 id 放回去。</summary>
    public void Restore(Attachment a)
    {
        using var conn = db.Open();
        conn.Execute("""
            INSERT OR IGNORE INTO attachments (id, excerpt_id, hash, kind, width, height, created_at)
            SELECT $id, $e, $h, $k, $w, $ht, $t WHERE EXISTS (SELECT 1 FROM excerpts WHERE id = $e)
            """, ("$id", a.Id), ("$e", a.ExcerptId), ("$h", a.Hash), ("$k", a.Kind), ("$w", a.Width), ("$ht", a.Height),
            ("$t", Database.ToDb(a.CreatedAt)));
    }

    /// <summary>附件文件夹里没有任何摘录（包括回收站里的）再用的文件，删掉。返回删除的个数。</summary>
    public int CleanupOrphans()
    {
        if (!System.IO.Directory.Exists(Directory)) return 0;
        var used = All().Select(a => a.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = 0;
        foreach (var file in new DirectoryInfo(Directory).GetFiles())
        {
            // 写到一半的临时文件、刚写好还没来得及关联的（一小时内）不动
            if (file.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
            if (used.Contains(file.Name) || DateTime.UtcNow - file.LastWriteTimeUtc < TimeSpan.FromHours(1)) continue;
            // 删除前二次确认数据库无引用且文件未被刷新，规避并发保存/撤销竞态
            file.Refresh();
            if (!file.Exists || DateTime.UtcNow - file.LastWriteTimeUtc < TimeSpan.FromHours(1)) continue;
            if (IsReferencedInDb(file.Name)) continue;
            try
            {
                file.Delete();
                removed++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return removed;
    }

    bool IsReferencedInDb(string fileName)
    {
        if (!IsValidFileName(fileName)) return false;
        using var conn = db.Open();
        return conn.Scalar("SELECT 1 FROM attachments WHERE hash = $h AND kind = $k LIMIT 1",
            ("$h", fileName[..64]), ("$k", fileName[65..])) is not null;
    }
}
