using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Suizhai.Core.Storage;

/// <summary>
/// 备份与恢复。2.0 起备份是一个 .zip：里面是数据库的完整副本（VACUUM INTO，WAL 模式下也一致）和一份清单（backup.json，列出用到的图片）。
/// <list type="bullet">
/// <item>手动备份、"恢复前自动备份"：图片直接打包在 zip 里（attachments/…），单独一个文件就能完整恢复。</item>
/// <item>每日自动备份：图片不重复打包，放在备份文件夹旁边共用的 attachments 文件夹里，按哈希增量复制（第二备份位置同理），
///   清理旧备份时一起清掉没有备份再用到的图片。</item>
/// </list>
/// 恢复时兼容 1.x 的 .db 备份。
/// </summary>
public sealed class BackupService(Database db, string backupDirectory, string? attachmentDirectory = null)
{
    public string BackupDirectory { get; } = backupDirectory;

    /// <summary>每日自动备份的文件名前缀。手动备份和"恢复前自动备份"不受自动清理影响。</summary>
    public const string AutoPrefix = "自动备份";

    const string DbEntry = "suizhai.db";
    const string ManifestEntry = "backup.json";
    const long MaxManifestBytes = 10L * 1024 * 1024;
    const long MaxAttachmentBytes = 64L * 1024 * 1024;
    const long MaxDatabaseBytes = 1024L * 1024 * 1024;

    /// <summary>zip 里放图片的文件夹，也是自动备份共用的图片文件夹名。</summary>
    public const string AttachmentFolder = "attachments";

    sealed class Manifest
    {
        public int Format { get; set; } = 2;
        public string Created { get; set; } = "";
        public bool Embedded { get; set; }
        public List<string> Attachments { get; set; } = [];
    }

    public string DefaultBackupPath(string prefix = "随摘备份", DateTime? localTime = null)
    {
        Directory.CreateDirectory(BackupDirectory);
        var baseName = $"{prefix}-{localTime ?? DateTime.Now:yyyyMMdd-HHmmss}";
        var path = Path.Combine(BackupDirectory, baseName + ".zip");
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(BackupDirectory, $"{baseName} ({i}).zip");
        return path;
    }

    /// <summary>完整备份（图片打包在里面）。路径以 .db 结尾时只备份数据库（旧格式）。</summary>
    public string CreateBackup(string? path = null) => CreateBackup(path, embedAttachments: true);

    /// <param name="embedAttachments">false：图片放到备份文件旁边的 attachments 文件夹里（按哈希，已有的不再复制）。</param>
    public string CreateBackup(string? path, bool embedAttachments)
    {
        path = Path.GetFullPath(path ?? DefaultBackupPath());
        if (File.Exists(path)) throw new IOException($"文件已存在：{path}");
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        if (path.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
        {
            using var conn = db.Open();
            conn.Execute("VACUUM INTO $path", ("$path", path));
            return path;
        }

        var tempDb = Path.Combine(folder, $".suizhai-backup-{Guid.NewGuid():N}.db");
        var tempZip = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var conn = db.Open()) conn.Execute("VACUUM INTO $path", ("$path", tempDb));
            var files = AttachmentNames(tempDb);
            if (!embedAttachments) CopyToPool(files, Path.Combine(folder, AttachmentFolder));

            using (var stream = new FileStream(tempZip, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(tempDb, DbEntry, CompressionLevel.Optimal);
                var manifest = new Manifest { Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Embedded = embedAttachments, Attachments = files };
                using (var writer = new StreamWriter(zip.CreateEntry(ManifestEntry).Open(), new UTF8Encoding(false)))
                    writer.Write(JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
                if (embedAttachments && attachmentDirectory is not null)
                    foreach (var name in files)
                    {
                        if (!AttachmentStore.IsValidFileName(name)) continue;
                        var source = AttachmentStore.SafeCombine(attachmentDirectory, name);
                        // 图片本来就是压缩过的格式，不再压一遍
                        if (File.Exists(source)) zip.CreateEntryFromFile(source, $"{AttachmentFolder}/{name}", CompressionLevel.NoCompression);
                    }
            }
            File.Move(tempZip, path);
            return path;
        }
        finally
        {
            TryDelete(tempDb);
            TryDelete(tempZip);
        }
    }

    /// <summary>数据库副本里用到的图片文件名。</summary>
    static List<string> AttachmentNames(string dbPath)
    {
        using var conn = OpenReadOnly(dbPath);
        if (conn.Scalar("SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'attachments'") is not long n || n == 0) return [];
        using var cmd = conn.Command("SELECT DISTINCT hash || '.' || kind FROM attachments ORDER BY 1", null);
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    /// <summary>把图片复制到共用的图片文件夹（已有的跳过）。找不到源文件的跳过（摘录可能刚删掉）。</summary>
    void CopyToPool(IEnumerable<string> files, string pool, string? sourceFolder = null)
    {
        sourceFolder ??= attachmentDirectory;
        if (sourceFolder is null) return;
        foreach (var name in files)
        {
            if (!AttachmentStore.IsValidFileName(name)) continue;
            var target = AttachmentStore.SafeCombine(pool, name);
            var source = AttachmentStore.SafeCombine(sourceFolder, name);
            if (File.Exists(target) || !File.Exists(source)) continue;
            Directory.CreateDirectory(pool);
            var temp = $"{target}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.Copy(source, temp, overwrite: true);
                File.Move(temp, target, overwrite: true);
            }
            catch
            {
                TryDelete(temp);
                throw;
            }
        }
    }

    static SqliteConnection OpenReadOnly(string path)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        conn.Open();
        return conn;
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void ExtractEntryLimited(ZipArchiveEntry entry, string targetPath, long maxBytes)
    {
        using var input = entry.Open();
        using var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                output.Dispose();
                TryDelete(targetPath);
                throw new InvalidDataException("备份文件解压体积超出安全限制。");
            }
            output.Write(buffer, 0, read);
        }
    }

    static string ReadEntryTextLimited(ZipArchiveEntry entry, long maxBytes)
    {
        using var input = entry.Open();
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        long total = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes) throw new InvalidDataException("备份清单体积超出安全限制。");
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    static Manifest? ReadManifest(ZipArchive zip)
    {
        if (zip.GetEntry(ManifestEntry) is not { } entry) return null;
        try
        {
            var manifest = JsonSerializer.Deserialize<Manifest>(ReadEntryTextLimited(entry, MaxManifestBytes));
            if (manifest is not null) manifest.Attachments ??= [];
            return manifest;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { return null; }
    }

    static Manifest? ReadManifest(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            return ReadManifest(zip);
        }
        catch (InvalidDataException) { return null; }
        catch (IOException) { return null; }
    }

    static bool IsZip(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    // ---------- 每日自动备份 ----------

    static IReadOnlyList<FileInfo> BackupFiles(string folder, string prefix) =>
        !Directory.Exists(folder) ? [] :
        new DirectoryInfo(folder).GetFiles()
            .Where(f => f.Name.StartsWith(prefix + "-", StringComparison.Ordinal)
                        && (f.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".db", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(f => Path.GetFileNameWithoutExtension(f.Name), StringComparer.Ordinal)
            .ToList();

    /// <summary>已有的自动备份（.zip，以及 1.x 留下的 .db），按时间从新到旧（文件名里的时间可以直接按字符串排序）。</summary>
    public IReadOnlyList<FileInfo> AutoBackups() => BackupFiles(BackupDirectory, AutoPrefix);

    /// <summary>最近一次自动备份的本地时间，没有时为 null。</summary>
    public DateTime? LastAutoBackupTime()
    {
        if (AutoBackups().FirstOrDefault() is not { } latest) return null;
        var stamp = latest.Name.Substring(AutoPrefix.Length + 1, Math.Min(15, latest.Name.Length - AutoPrefix.Length - 1));
        return DateTime.TryParseExact(stamp, "yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var t) ? t : latest.LastWriteTime;
    }

    /// <summary>今天（本地日期）还没有自动备份时为 true。</summary>
    public bool IsAutoBackupDue(DateTime nowLocal) => LastAutoBackupTime() is not { } last || last.Date < nowLocal.Date;

    /// <summary>
    /// 到期就做一次自动备份（图片放进共用的图片文件夹），然后只保留最近 keep 份自动备份。
    /// 返回新备份的路径；今天已经备份过时返回 null。
    /// </summary>
    public string? RunAutoBackupIfDue(DateTime nowLocal, int keep)
    {
        if (!IsAutoBackupDue(nowLocal)) return null;
        var path = CreateBackup(DefaultBackupPath(AutoPrefix, nowLocal), embedAttachments: false);
        PruneAutoBackups(keep);
        return path;
    }

    /// <summary>删除超出保留份数的旧自动备份，并清掉不再被任何备份用到的共用图片。返回删除的备份数。删不掉的（被占用等）跳过。</summary>
    public int PruneAutoBackups(int keep)
    {
        var removed = PruneFolder(BackupDirectory, keep);
        PrunePool(BackupDirectory);
        return removed;
    }

    static int PruneFolder(string folder, int keep)
    {
        var removed = 0;
        foreach (var old in BackupFiles(folder, AutoPrefix).Skip(Math.Max(1, keep)))
        {
            try
            {
                old.Delete();
                removed++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return removed;
    }

    /// <summary>共用图片文件夹里，文件夹中任何一份不内嵌图片的自动备份都不再列出的图片，删掉。</summary>
    static void PrunePool(string folder)
    {
        var pool = Path.Combine(folder, AttachmentFolder);
        if (!Directory.Exists(pool)) return;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 只检查随摘自己创建的自动备份 zip，避免第二备份目录里的无关 zip 永久阻断清理
        foreach (var zip in new DirectoryInfo(folder).GetFiles("*.zip"))
        {
            if (!zip.Name.StartsWith(AutoPrefix + "-", StringComparison.Ordinal)) continue;
            var manifest = ReadManifest(zip.FullName);
            // 读不出清单的自动备份：保守起见什么都不删
            if (manifest is null) return;
            if (!manifest.Embedded) used.UnionWith(manifest.Attachments);
        }
        foreach (var file in new DirectoryInfo(pool).GetFiles())
        {
            if (file.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
            if (!used.Contains(file.Name)) TryDelete(file.FullName);
        }
    }

    // ---------- 第二备份位置 ----------

    /// <summary>
    /// 把最新的一份自动备份复制到第二个位置（U 盘、另一块硬盘、网盘同步文件夹），那里已经有了就不重复复制；
    /// 它用到的图片按哈希复制到那里的 attachments 文件夹（已有的跳过）。
    /// 然后让那里也只保留最近 keep 份自动备份（只清理"自动备份-"开头的文件和没用的共用图片，别的文件不碰）。
    /// 返回复制过去的文件路径；没有需要复制的返回 null。文件夹不可用时抛出异常，由调用方记录。
    /// </summary>
    public string? MirrorLatestAutoBackup(string mirrorFolder, int keep)
    {
        if (AutoBackups().FirstOrDefault() is not { } latest) return null;
        mirrorFolder = Path.GetFullPath(mirrorFolder);
        if (string.Equals(mirrorFolder.TrimEnd('\\'), Path.GetFullPath(BackupDirectory).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("第二位置不能和本地备份文件夹相同。");
        Directory.CreateDirectory(mirrorFolder);

        string? copied = null;
        var target = Path.Combine(mirrorFolder, latest.Name);
        if (!File.Exists(target))
        {
            // 先把图片复制过去，再复制备份：中途断开（拔 U 盘）不会留下缺图片的"完整"备份
            if (IsZip(latest.FullName) && ReadManifest(latest.FullName) is { Embedded: false } manifest)
                CopyToPool(manifest.Attachments, Path.Combine(mirrorFolder, AttachmentFolder), Path.Combine(BackupDirectory, AttachmentFolder));
            // 先复制成临时文件再改名：复制到一半断开不会留下看起来完整的坏备份
            var temp = $"{target}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.Copy(latest.FullName, temp, overwrite: true);
                File.Move(temp, target, overwrite: true);
            }
            catch
            {
                TryDelete(temp);
                throw;
            }
            copied = target;
        }

        PruneFolder(mirrorFolder, keep);
        PrunePool(mirrorFolder);
        return copied;
    }

    /// <summary>第二位置里的自动备份，按时间从新到旧。文件夹不存在时为空。</summary>
    public static IReadOnlyList<FileInfo> MirrorAutoBackups(string mirrorFolder) => BackupFiles(mirrorFolder, AutoPrefix);

    // ---------- 检查与恢复 ----------

    /// <summary>检查备份文件（.zip 或旧的 .db）是否完整、是否是随摘的数据。返回问题描述，没问题返回 null。</summary>
    public static string? Validate(string path)
    {
        if (!File.Exists(path)) return "备份文件不存在。";
        if (!IsZip(path)) return ValidateDatabase(path);
        string? temp = null;
        try
        {
            using (var zip = ZipFile.OpenRead(path))
            {
                if (zip.GetEntry(ManifestEntry) is not null)
                {
                    var manifest = ReadManifest(zip);
                    if (manifest is null) return "备份清单已损坏或超出大小限制。";
                    if (manifest.Attachments.Any(name => !AttachmentStore.IsValidFileName(name)))
                        return "备份清单包含非法的附件文件名。";
                }
            }
            temp = ExtractDatabase(path);
            return temp is null ? "这个文件不是随摘的备份（里面没有数据库）。" : ValidateDatabase(temp);
        }
        catch (InvalidDataException ex)
        {
            return ex.Message.Length > 0 ? ex.Message : "备份文件已损坏，无法解压。";
        }
        catch (IOException ex)
        {
            return $"无法读取备份文件：{ex.Message}";
        }
        finally
        {
            if (temp is not null) TryDelete(temp);
        }
    }

    static string? ValidateDatabase(string path)
    {
        try
        {
            using var conn = OpenReadOnly(path);
            var tables = Convert.ToInt64(conn.Scalar(
                "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name IN ('excerpts', 'categories', 'excerpt_fts')"));
            if (tables < 3)
                return "这个文件不是随摘的数据库。";
            var version = Migrations.CurrentVersion(conn);
            if (version < 1) return "这个文件不是有效的随摘数据库（缺少版本信息）。";
            if (version > Migrations.LatestVersion) return "备份来自更新版本的程序，当前版本无法恢复。";
            var check = conn.Scalar("PRAGMA integrity_check") as string;
            return check == "ok" ? null : $"备份文件已损坏：{check}";
        }
        catch (SqliteException ex)
        {
            return $"无法读取备份文件：{ex.Message}";
        }
    }

    /// <summary>把 zip 里的数据库解压到临时文件，返回路径；没有数据库返回 null。用完由调用方删除。</summary>
    public static string? ExtractDatabase(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.GetEntry(DbEntry) is not { } entry) return null;
        var temp = Path.Combine(Path.GetTempPath(), $"suizhai-restore-{Guid.NewGuid():N}.db");
        try
        {
            ExtractEntryLimited(entry, temp, MaxDatabaseBytes);
            return temp;
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>
    /// 备份里图片的来源：zip 里打包的，或者备份文件旁边共用的 attachments 文件夹里的。
    /// 返回（文件名 → 打开它的办法）；找不到的列在 missing 里。
    /// </summary>
    public static IReadOnlyList<string> CopyAttachmentsFromBackup(string backupPath, AttachmentStore target, out int missing)
    {
        missing = 0;
        var copied = new List<string>();
        if (!IsZip(backupPath)) return copied;
        using var zip = ZipFile.OpenRead(backupPath);
        var manifest = ReadManifest(zip);
        if (manifest is null) return copied;
        var pool = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(backupPath))!, AttachmentFolder);
        foreach (var name in manifest.Attachments)
        {
            if (!AttachmentStore.IsValidFileName(name))
                throw new InvalidDataException($"备份清单包含非法的附件文件名：{name}");
            var targetPath = target.PathOf(name);
            if (File.Exists(targetPath))
            {
                // 刷新已有文件修改时间，避免覆盖数据库前被后台孤儿清理误删
                AttachmentStore.TouchFile(targetPath);
                continue;
            }
            if (zip.GetEntry($"{AttachmentFolder}/{name}") is { } entry)
            {
                Directory.CreateDirectory(target.Directory);
                var temp = $"{targetPath}.{Guid.NewGuid():N}.tmp";
                try
                {
                    ExtractEntryLimited(entry, temp, MaxAttachmentBytes);
                    File.Move(temp, targetPath, overwrite: true);
                    AttachmentStore.TouchFile(targetPath);
                }
                catch
                {
                    TryDelete(temp);
                    throw;
                }
                copied.Add(name);
            }
            else
            {
                var poolPath = AttachmentStore.SafeCombine(pool, name);
                if (File.Exists(poolPath))
                {
                    target.Import(poolPath, name);
                    copied.Add(name);
                }
                else missing++;
            }
        }
        return copied;
    }

    /// <summary>从备份恢复，返回恢复前自动另存的那份备份的路径。</summary>
    public string Restore(string backupPath) => Restore(backupPath, out _);

    /// <summary>
    /// 从备份恢复。恢复前先把当前数据完整备份一份（含图片）。先在临时副本上验通迁移，再用 SQLite 在线备份接口整体覆盖当前库；
    /// 若覆盖或初始化中途失败，自动用恢复前安全备份回滚主库。
    /// 再把备份里的图片放回附件文件夹（已有的不动）。missingImages：备份里列出但找不到文件的图片数。
    /// </summary>
    public string Restore(string backupPath, out int missingImages)
    {
        missingImages = 0;
        backupPath = Path.GetFullPath(backupPath);
        if (Validate(backupPath) is { } problem) throw new InvalidOperationException(problem);
        if (string.Equals(backupPath, db.FilePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("不能用当前数据库自身来恢复。");

        var safety = CreateBackup(DefaultBackupPath("恢复前自动备份"));
        string? staged = null;
        try
        {
            // 始终在独立临时副本上预跑迁移，确保迁移成功后才动活库
            if (IsZip(backupPath))
            {
                staged = ExtractDatabase(backupPath) ?? throw new InvalidOperationException("备份里没有数据库。");
            }
            else
            {
                staged = Path.Combine(Path.GetTempPath(), $"suizhai-restore-{Guid.NewGuid():N}.db");
                File.Copy(backupPath, staged, overwrite: true);
            }
            using (var stageConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = staged, Pooling = false }.ToString()))
            {
                stageConn.Open();
                stageConn.Execute("PRAGMA foreign_keys = ON;");
                Migrations.Apply(stageConn);
            }

            // 先按内容哈希复制附件，若 zip 内附件损坏或触发体积上限可提前中止，绝不污染活库
            if (attachmentDirectory is not null)
                CopyAttachmentsFromBackup(backupPath, new AttachmentStore(db, attachmentDirectory), out missingImages);

            try
            {
                db.InvalidateSchemaVersion();
                using (var from = OpenReadOnly(staged))
                using (var to = db.Open())
                    from.BackupDatabase(to);
                db.Initialize();
            }
            catch (Exception restoreEx)
            {
                if (!TryRollbackFromSafety(safety, out var rollbackError))
                {
                    throw new IOException(
                        $"恢复失败，且自动回滚原数据也未成功（{rollbackError}）。恢复前安全备份保存在：{safety}",
                        restoreEx);
                }
                throw;
            }
        }
        finally
        {
            if (staged is not null)
            {
                TryDelete(staged);
                TryDelete(staged + "-wal");
                TryDelete(staged + "-shm");
            }
        }
        return safety;
    }

    bool TryRollbackFromSafety(string safetyZipPath, out string? error)
    {
        error = null;
        string? safetyDb = null;
        try
        {
            safetyDb = ExtractDatabase(safetyZipPath);
            if (safetyDb is null)
            {
                error = "安全备份中缺少数据库文件";
                return false;
            }
            db.InvalidateSchemaVersion();
            using (var from = OpenReadOnly(safetyDb))
            using (var to = db.Open())
                from.BackupDatabase(to);
            db.Initialize();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (safetyDb is not null) TryDelete(safetyDb);
        }
    }
}
