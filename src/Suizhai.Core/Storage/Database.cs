using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Suizhai.Core.Storage;

public sealed class Database
{
    readonly string _connectionString;
    static int _poolEpoch;
    int _cachedSchemaEpoch;
    int _cachedSchemaVersion;

    public string FilePath { get; }

    public Database(string filePath)
    {
        FilePath = Path.GetFullPath(filePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = FilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = true,
            DefaultTimeout = 5,
        }.ToString();
    }

    public SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        conn.Execute("PRAGMA busy_timeout = 5000;");
        conn.Execute("PRAGMA synchronous = NORMAL;");
        return conn;
    }

    /// <summary>建库或升级到最新结构。backupBeforeUpgrade：需要升级已有数据时，先把升级前的副本存到这个文件夹。</summary>
    public void Initialize(string? backupBeforeUpgrade = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        using var conn = Open();
        conn.Execute("PRAGMA journal_mode = WAL;");
        Migrations.Apply(conn, backupBeforeUpgrade);
        EnsurePerformanceIndexes(conn);
        _cachedSchemaEpoch = Volatile.Read(ref _poolEpoch);
        Volatile.Write(ref _cachedSchemaVersion, Migrations.LatestVersion);
    }

    /// <summary>幂等补齐大库查询与关联清理所需的高频索引，不改动 schema 版本号以保持向下兼容。</summary>
    static void EnsurePerformanceIndexes(SqliteConnection conn)
    {
        conn.Execute("""
            CREATE INDEX IF NOT EXISTS ix_excerpt_tags_tag ON excerpt_tags (tag_id, excerpt_id);
            CREATE INDEX IF NOT EXISTS ix_excerpts_active_created ON excerpts (created_at, id) WHERE deleted_at IS NULL;
            CREATE INDEX IF NOT EXISTS ix_excerpts_trash_deleted ON excerpts (deleted_at) WHERE deleted_at IS NOT NULL;
            CREATE INDEX IF NOT EXISTS ix_excerpts_updated ON excerpts (updated_at) WHERE deleted_at IS NULL;
            CREATE INDEX IF NOT EXISTS ix_excerpts_color ON excerpts (color_label) WHERE deleted_at IS NULL AND color_label IS NOT NULL;
            CREATE INDEX IF NOT EXISTS ix_excerpts_bilingual ON excerpts (id) WHERE deleted_at IS NULL AND translation <> '';
            CREATE INDEX IF NOT EXISTS ix_attachments_hash_kind ON attachments (hash, kind);
            CREATE INDEX IF NOT EXISTS ix_review_items_due ON review_items (due_date, interval_days, excerpt_id);
            CREATE INDEX IF NOT EXISTS ix_source_memory_cat ON source_category_memory (category_id);
            """);
    }

    /// <summary>主动失效架构版本缓存（用于恢复/回滚覆盖数据库文件后）。</summary>
    internal void InvalidateSchemaVersion() => Volatile.Write(ref _cachedSchemaVersion, 0);

    /// <summary>读取并缓存当前架构版本；已升级到最新版本后不再每次写入都查 PRAGMA user_version。</summary>
    internal int GetSchemaVersion(SqliteConnection conn, SqliteTransaction? tx = null)
    {
        var epoch = Volatile.Read(ref _poolEpoch);
        var cached = Volatile.Read(ref _cachedSchemaVersion);
        if (cached >= Migrations.LatestVersion && Volatile.Read(ref _cachedSchemaEpoch) == epoch) return cached;
        var current = Convert.ToInt32(tx is null ? conn.Scalar("PRAGMA user_version;") : conn.Scalar(tx, "PRAGMA user_version;"));
        if (current >= Migrations.LatestVersion)
        {
            Volatile.Write(ref _cachedSchemaEpoch, epoch);
            Volatile.Write(ref _cachedSchemaVersion, current);
        }
        return current;
    }

    /// <summary>释放连接池，让数据库文件可以被替换或删除。</summary>
    public static void ReleaseFileHandles()
    {
        Interlocked.Increment(ref _poolEpoch);
        SqliteConnection.ClearAllPools();
    }

    internal static string ToDb(DateTime time) =>
        time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// 读时间。库里的时间都是 <see cref="ToDb"/> 写的固定格式（yyyy-MM-ddTHH:mm:ss.fffZ），按位置直接取数字，
    /// 比 DateTime.Parse 快很多（列表一次要读上万个）；格式不一样的（很早的数据、手改过的）再交给 DateTime.Parse。
    /// </summary>
    internal static DateTime FromDb(string text)
    {
        if (text.Length == 24 && text[4] == '-' && text[7] == '-' && text[10] == 'T' && text[13] == ':' && text[16] == ':' && text[19] == '.' && text[23] == 'Z')
        {
            static int D(string s, int i, int n)
            {
                var v = 0;
                for (var k = i; k < i + n; k++)
                {
                    var c = s[k] - '0';
                    if ((uint)c > 9) return -1;
                    v = v * 10 + c;
                }
                return v;
            }
            int y = D(text, 0, 4), mo = D(text, 5, 2), d = D(text, 8, 2), h = D(text, 11, 2), mi = D(text, 14, 2), s = D(text, 17, 2), ms = D(text, 20, 3);
            if (y > 0 && mo is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, mo) && h is >= 0 and < 24 && mi is >= 0 and < 60 && s is >= 0 and < 60 && ms >= 0)
                return new DateTime(y, mo, d, h, mi, s, ms, DateTimeKind.Utc);
        }
        return DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
    }
}

internal static class SqliteExtensions
{
    /// <summary>显式开启 IMMEDIATE 写事务，避免 WAL 下读后升级写锁忽略 busy_timeout 直接报 SQLITE_BUSY_SNAPSHOT。</summary>
    public static SqliteTransaction BeginImmediateTransaction(this SqliteConnection conn) =>
        conn.BeginTransaction(deferred: false);

    public static int Execute(this SqliteConnection conn, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = conn.Command(sql, null, args);
        return cmd.ExecuteNonQuery();
    }

    public static int Execute(this SqliteConnection conn, SqliteTransaction tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = conn.Command(sql, tx, args);
        return cmd.ExecuteNonQuery();
    }

    public static object? Scalar(this SqliteConnection conn, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = conn.Command(sql, null, args);
        return cmd.ExecuteScalar();
    }

    public static object? Scalar(this SqliteConnection conn, SqliteTransaction tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = conn.Command(sql, tx, args);
        return cmd.ExecuteScalar();
    }

    public static SqliteCommand Command(this SqliteConnection conn, string sql, SqliteTransaction? tx, params (string Name, object? Value)[] args)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }
}
