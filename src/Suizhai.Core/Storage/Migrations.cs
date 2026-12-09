using Microsoft.Data.Sqlite;

namespace Suizhai.Core.Storage;

/// <summary>版本化迁移：PRAGMA user_version 记录当前版本，每个版本在单独事务中执行。</summary>
public static class Migrations
{
    static readonly string[] Steps =
    [
        // v1：初始结构
        """
        CREATE TABLE categories (
            id          INTEGER PRIMARY KEY,
            name        TEXT NOT NULL UNIQUE COLLATE NOCASE,
            is_inbox    INTEGER NOT NULL DEFAULT 0,
            sort_order  INTEGER NOT NULL DEFAULT 0,
            created_at  TEXT NOT NULL
        );
        INSERT INTO categories (id, name, is_inbox, sort_order, created_at)
        VALUES (1, '收件箱', 1, 0, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

        CREATE TABLE excerpts (
            id              INTEGER PRIMARY KEY,
            body            TEXT NOT NULL,
            note            TEXT NOT NULL DEFAULT '',
            category_id     INTEGER NOT NULL REFERENCES categories(id),
            source_app      TEXT NOT NULL DEFAULT '',
            source_process  TEXT NOT NULL DEFAULT '',
            source_title    TEXT NOT NULL DEFAULT '',
            source_url      TEXT NOT NULL DEFAULT '',
            capture_method  TEXT NOT NULL DEFAULT '',
            content_hash    TEXT NOT NULL,
            created_at      TEXT NOT NULL,
            updated_at      TEXT NOT NULL,
            deleted_at      TEXT NULL
        );
        CREATE INDEX ix_excerpts_category ON excerpts (category_id, deleted_at, created_at);
        CREATE INDEX ix_excerpts_created ON excerpts (created_at);
        CREATE INDEX ix_excerpts_hash ON excerpts (content_hash);

        CREATE TABLE tags (
            id    INTEGER PRIMARY KEY,
            name  TEXT NOT NULL UNIQUE COLLATE NOCASE
        );
        CREATE TABLE excerpt_tags (
            excerpt_id  INTEGER NOT NULL REFERENCES excerpts(id) ON DELETE CASCADE,
            tag_id      INTEGER NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
            PRIMARY KEY (excerpt_id, tag_id)
        );

        -- rowid 与 excerpts.id 一致，由 ExcerptStore 在同一事务中维护
        CREATE VIRTUAL TABLE excerpt_fts USING fts5 (body, note, tags, source_title, tokenize = 'trigram');
        """,

        // v2：星标。NULL 表示没有加星标，否则是加星标的时间
        """
        ALTER TABLE excerpts ADD COLUMN starred_at TEXT NULL;
        CREATE INDEX ix_excerpts_starred ON excerpts (starred_at) WHERE starred_at IS NOT NULL;
        """,

        // v3：来源的自定义名称与合并。key 是来源分组键；title 不为空时代替自动名称；
        // merged_into 不为空时，这个来源的摘录（包括以后新存的）都归到那个来源下
        """
        CREATE TABLE source_aliases (
            key          TEXT PRIMARY KEY,
            title        TEXT NULL,
            merged_into  TEXT NULL
        );
        CREATE INDEX ix_source_aliases_merged ON source_aliases (merged_into) WHERE merged_into IS NOT NULL;
        """,

        // v4（2.0）：一次加上 2.0 要用的全部结构，测试版之间不再升级数据库
        //  - 子分类（最多两级）、分类颜色；摘录颜色标签
        //  - 图片附件（文件在 data\attachments，按内容哈希命名）、摘录之间的关联、回顾计划
        //  - 智能视图（保存的搜索）、来源 → 默认分类
        """
        ALTER TABLE categories ADD COLUMN parent_id INTEGER NULL REFERENCES categories(id);
        ALTER TABLE categories ADD COLUMN color TEXT NULL;
        CREATE INDEX ix_categories_parent ON categories (parent_id) WHERE parent_id IS NOT NULL;

        ALTER TABLE excerpts ADD COLUMN color_label INTEGER NULL;

        CREATE TABLE attachments (
            id          INTEGER PRIMARY KEY,
            excerpt_id  INTEGER NOT NULL REFERENCES excerpts(id) ON DELETE CASCADE,
            hash        TEXT NOT NULL,
            kind        TEXT NOT NULL,
            width       INTEGER NULL,
            height      INTEGER NULL,
            created_at  TEXT NOT NULL
        );
        CREATE INDEX ix_attachments_excerpt ON attachments (excerpt_id);

        CREATE TABLE excerpt_links (
            from_id     INTEGER NOT NULL REFERENCES excerpts(id) ON DELETE CASCADE,
            to_id       INTEGER NOT NULL REFERENCES excerpts(id) ON DELETE CASCADE,
            created_at  TEXT NOT NULL,
            PRIMARY KEY (from_id, to_id)
        );
        CREATE INDEX ix_excerpt_links_to ON excerpt_links (to_id);

        CREATE TABLE review_items (
            excerpt_id        INTEGER PRIMARY KEY REFERENCES excerpts(id) ON DELETE CASCADE,
            due_date          TEXT NOT NULL,
            interval_days     INTEGER NOT NULL DEFAULT 1,
            reviews           INTEGER NOT NULL DEFAULT 0,
            last_reviewed_at  TEXT NULL
        );

        CREATE TABLE saved_views (
            id          INTEGER PRIMARY KEY,
            name        TEXT NOT NULL UNIQUE COLLATE NOCASE,
            query       TEXT NOT NULL,
            sort_order  INTEGER NOT NULL DEFAULT 0,
            created_at  TEXT NOT NULL
        );

        CREATE TABLE source_category_memory (
            source_key   TEXT PRIMARY KEY,
            category_id  INTEGER NOT NULL REFERENCES categories(id) ON DELETE CASCADE,
            updated_at   TEXT NOT NULL
        );
        """,
        // v5：双语摘录，原文哈希仍用于重复检测。
        """
        ALTER TABLE excerpts ADD COLUMN translation TEXT NOT NULL DEFAULT '';
        """,
        // v6：一条摘录可以出现在多份有独立顺序的素材清单中。
        """
        CREATE TABLE material_lists (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL UNIQUE COLLATE NOCASE
        );
        CREATE TABLE material_list_entries (
            list_id INTEGER NOT NULL REFERENCES material_lists(id) ON DELETE CASCADE,
            excerpt_id INTEGER NOT NULL REFERENCES excerpts(id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            PRIMARY KEY (list_id, excerpt_id)
        );
        CREATE INDEX ix_material_list_order ON material_list_entries(list_id, position);
        CREATE INDEX ix_material_list_excerpt ON material_list_entries(excerpt_id);
        """,
    ];

    public static int LatestVersion => Steps.Length;

    /// <summary>测试用：把空库建到指定的旧版本结构，用来检查从旧版本升级。</summary>
    public static void ApplyUpTo(SqliteConnection conn, int target)
    {
        for (var v = CurrentVersion(conn); v < Math.Min(target, LatestVersion); v++)
        {
            using var tx = conn.BeginTransaction();
            conn.Execute(tx, Steps[v]);
            conn.Execute(tx, $"PRAGMA user_version = {v + 1};");
            tx.Commit();
        }
    }

    public static int CurrentVersion(SqliteConnection conn) => Convert.ToInt32(conn.Scalar("PRAGMA user_version;"));

    /// <param name="backupBeforeUpgrade">
    /// 已有数据需要升级时，先在这个文件夹里留一份升级前的完整副本（升级后旧版程序打不开新库，靠它退回）。null 表示不备份。
    /// </param>
    public static void Apply(SqliteConnection conn, string? backupBeforeUpgrade = null)
    {
        var version = CurrentVersion(conn);
        if (version > LatestVersion)
            throw new InvalidOperationException($"数据库版本（{version}）比程序支持的版本（{LatestVersion}）新，请使用新版程序打开。");

        if (version > 0 && version < LatestVersion && backupBeforeUpgrade is not null)
        {
            Directory.CreateDirectory(backupBeforeUpgrade);
            var path = Path.Combine(backupBeforeUpgrade, $"升级前自动备份-v{version}-{DateTime.Now:yyyyMMdd-HHmmss}.db");
            for (var i = 2; File.Exists(path); i++) path = Path.Combine(backupBeforeUpgrade, $"升级前自动备份-v{version}-{DateTime.Now:yyyyMMdd-HHmmss} ({i}).db");
            conn.Execute("VACUUM INTO $path", ("$path", path));
        }

        for (var v = version; v < LatestVersion; v++)
        {
            using var tx = conn.BeginTransaction();
            conn.Execute(tx, Steps[v]);
            conn.Execute(tx, $"PRAGMA user_version = {v + 1};");
            tx.Commit();
        }
    }
}
