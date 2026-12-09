using Microsoft.Data.Sqlite;

namespace Suizhai.Core.Storage;

/// <summary>标签查询与批量维护（独立管理 tags 与 excerpt_tags 关系表）。</summary>
public sealed class TagStore(Database db)
{
    /// <summary>每个标签被多少条未删除的摘录使用，按数量从多到少；没有被使用的标签不列出。</summary>
    public IReadOnlyList<TagCount> TagCounts()
    {
        using var conn = db.Open();
        using var cmd = conn.Command("""
            SELECT t.name, COUNT(*) AS n
            FROM tags t JOIN excerpt_tags et ON et.tag_id = t.id JOIN excerpts e ON e.id = et.excerpt_id
            WHERE e.deleted_at IS NULL
            GROUP BY t.id
            ORDER BY n DESC, t.name COLLATE NOCASE
            """, null);
        using var r = cmd.ExecuteReader();
        var list = new List<TagCount>();
        while (r.Read()) list.Add(new TagCount(r.GetString(0), r.GetInt32(1)));
        return list;
    }

    public IReadOnlyList<string> AllTags()
    {
        using var conn = db.Open();
        using var cmd = conn.Command("SELECT name FROM tags ORDER BY name COLLATE NOCASE", null);
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    /// <summary>给多条摘录加上标签（保留原有标签）。</summary>
    public int AddTagsMany(IReadOnlyCollection<long> ids, IReadOnlyList<string> tags)
    {
        var clean = tags.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (clean.Count == 0) return 0;
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var now = Database.ToDb(DateTime.UtcNow);
        foreach (var tag in clean) conn.Execute(tx, "INSERT INTO tags (name) VALUES ($name) ON CONFLICT (name) DO NOTHING", ("$name", tag));
        var n = 0;
        foreach (var id in ids)
        {
            if (conn.Execute(tx, "UPDATE excerpts SET updated_at = $now WHERE id = $id AND deleted_at IS NULL", ("$now", now), ("$id", id)) == 0)
                continue;
            foreach (var tag in clean)
                conn.Execute(tx, "INSERT OR IGNORE INTO excerpt_tags (excerpt_id, tag_id) SELECT $id, id FROM tags WHERE name = $name",
                    ("$id", id), ("$name", tag));
            ExcerptStore.RefreshFts(db, conn, tx, id);
            n++;
        }
        tx.Commit();
        return n;
    }

    /// <summary>从每条摘录上去掉指定的标签（撤销"批量加标签"用：只去掉当时新加上的那些）。</summary>
    public int RemoveTagsMany(IReadOnlyDictionary<long, IReadOnlyList<string>> removals)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var now = Database.ToDb(DateTime.UtcNow);
        var n = 0;
        foreach (var (id, tags) in removals)
        {
            if (tags.Count == 0) continue;
            var removed = tags.Sum(tag => conn.Execute(tx,
                "DELETE FROM excerpt_tags WHERE excerpt_id = $id AND tag_id IN (SELECT id FROM tags WHERE name = $name)",
                ("$id", id), ("$name", tag)));
            if (removed == 0) continue;
            conn.Execute(tx, "UPDATE excerpts SET updated_at = $now WHERE id = $id", ("$now", now), ("$id", id));
            ExcerptStore.RefreshFts(db, conn, tx, id);
            n++;
        }
        if (n > 0) DeleteUnusedTags(conn, tx);
        tx.Commit();
        return n;
    }

    internal static void SetTags(SqliteConnection conn, SqliteTransaction tx, long id, IReadOnlyList<string> tags, bool cleanupUnused = true)
    {
        var removed = conn.Execute(tx, "DELETE FROM excerpt_tags WHERE excerpt_id = $id", ("$id", id));
        foreach (var tag in tags.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            conn.Execute(tx, "INSERT INTO tags (name) VALUES ($name) ON CONFLICT (name) DO NOTHING", ("$name", tag));
            conn.Execute(tx, """
                INSERT OR IGNORE INTO excerpt_tags (excerpt_id, tag_id)
                SELECT $id, id FROM tags WHERE name = $name
                """, ("$id", id), ("$name", tag));
        }
        if (cleanupUnused && removed > 0) DeleteUnusedTags(conn, tx);
    }

    internal static void DeleteUnusedTags(SqliteConnection conn, SqliteTransaction tx) =>
        conn.Execute(tx, "DELETE FROM tags WHERE id NOT IN (SELECT tag_id FROM excerpt_tags)");
}
