using Microsoft.Data.Sqlite;

namespace Suizhai.Core.Storage;

public sealed record MaterialList(long Id, string Name);
public sealed record MaterialEntry(long ExcerptId, bool InTrash);

public sealed class MaterialListStore(Database db)
{
    public IReadOnlyList<MaterialList> List()
    {
        using var conn = db.Open();
        using var cmd = conn.Command("SELECT id, name FROM material_lists ORDER BY name, id", null);
        using var reader = cmd.ExecuteReader();
        var lists = new List<MaterialList>();
        while (reader.Read()) lists.Add(new(reader.GetInt64(0), reader.GetString(1)));
        return lists;
    }

    public long Create(string name) => SaveName(null, name);
    public void Rename(long id, string name) => SaveName(id, name);

    long SaveName(long? id, string name)
    {
        using var conn = db.Open();
        return SaveName(conn, null, id, name);
    }

    public int CreateAndAdd(string name, IEnumerable<long> excerptIds)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var id = SaveName(conn, tx, null, name);
        var count = Add(conn, tx, id, excerptIds);
        if (count == 0) throw new InvalidOperationException("所选摘录已不存在或在回收站中。");
        tx.Commit();
        return count;
    }

    static long SaveName(SqliteConnection conn, SqliteTransaction? tx, long? id, string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 50) throw new InvalidOperationException("清单名称须为 1 至 50 个字。");
        const string insert = "INSERT INTO material_lists(name) VALUES ($name) RETURNING id";
        const string update = "UPDATE material_lists SET name = $name WHERE id = $id RETURNING id";
        try
        {
            using var cmd = id is { } key ? conn.Command(update, tx, ("$name", name), ("$id", key))
                : conn.Command(insert, tx, ("$name", name));
            return (long?)cmd.ExecuteScalar() ?? throw new InvalidOperationException("这份清单已不存在。");
        }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 2067)
        {
            throw new InvalidOperationException($"已经有名为「{name}」的清单。");
        }
    }

    public void Delete(long id)
    {
        using var conn = db.Open();
        conn.Execute("DELETE FROM material_lists WHERE id = $id", ("$id", id));
    }

    public IReadOnlyList<MaterialEntry> Entries(long listId)
    {
        using var conn = db.Open();
        using var cmd = conn.Command("""
            SELECT m.excerpt_id, e.deleted_at IS NOT NULL
            FROM material_list_entries m JOIN excerpts e ON e.id = m.excerpt_id
            WHERE m.list_id = $list ORDER BY m.position, m.excerpt_id
            """, null, ("$list", listId));
        using var reader = cmd.ExecuteReader();
        var entries = new List<MaterialEntry>();
        while (reader.Read()) entries.Add(new(reader.GetInt64(0), reader.GetBoolean(1)));
        return entries;
    }

    public int Add(long listId, IEnumerable<long> excerptIds)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var count = Add(conn, tx, listId, excerptIds);
        tx.Commit();
        return count;
    }

    static int Add(SqliteConnection conn, SqliteTransaction tx, long listId, IEnumerable<long> excerptIds)
    {
        var count = 0;
        foreach (var id in excerptIds)
        {
            count += conn.Execute(tx, """
                INSERT INTO material_list_entries(list_id, excerpt_id, position)
                SELECT $list, e.id, (SELECT COALESCE(MAX(position), 0) + 1 FROM material_list_entries WHERE list_id = $list)
                FROM excerpts e WHERE e.id = $excerpt AND e.deleted_at IS NULL
                ON CONFLICT(list_id, excerpt_id) DO NOTHING
                """, ("$list", listId), ("$excerpt", id));
        }
        return count;
    }

    public void Remove(long listId, long excerptId)
    {
        using var conn = db.Open();
        conn.Execute("DELETE FROM material_list_entries WHERE list_id = $list AND excerpt_id = $excerpt",
            ("$list", listId), ("$excerpt", excerptId));
    }

    public void Move(long listId, long excerptId, int direction)
    {
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var position = (long?)conn.Scalar(tx, "SELECT position FROM material_list_entries WHERE list_id = $list AND excerpt_id = $excerpt",
            ("$list", listId), ("$excerpt", excerptId));
        if (position is null) return;
        var comparison = direction == -1 ? "<" : ">";
        var order = direction == -1 ? "DESC" : "ASC";
        var neighbor = (long?)conn.Scalar(tx, $"""
            SELECT position FROM material_list_entries
            WHERE list_id = $list AND position {comparison} $position
            ORDER BY position {order} LIMIT 1
            """, ("$list", listId), ("$position", position));
        if (neighbor is null) return;
        conn.Execute(tx, """
            UPDATE material_list_entries SET position = CASE position WHEN $position THEN $neighbor ELSE $position END
            WHERE list_id = $list AND position IN ($position, $neighbor)
            """, ("$list", listId), ("$position", position), ("$neighbor", neighbor));
        tx.Commit();
    }

    /// <summary>把指定摘录直接移动到目标索引位置（0-based），用于素材清单鼠标拖拽重排。</summary>
    public void MoveTo(long listId, long excerptId, int targetIndex)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var ids = new List<long>();
        using (var cmd = conn.Command("""
            SELECT excerpt_id FROM material_list_entries
            WHERE list_id = $list ORDER BY position, excerpt_id
            """, tx, ("$list", listId)))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read()) ids.Add(reader.GetInt64(0));
        }
        var currentIndex = ids.IndexOf(excerptId);
        if (currentIndex < 0) return;
        targetIndex = Math.Clamp(targetIndex, 0, ids.Count - 1);
        if (currentIndex == targetIndex) return;
        ids.RemoveAt(currentIndex);
        ids.Insert(targetIndex, excerptId);
        for (var i = 0; i < ids.Count; i++)
        {
            conn.Execute(tx, """
                UPDATE material_list_entries SET position = $pos
                WHERE list_id = $list AND excerpt_id = $excerpt
                """, ("$pos", i + 1L), ("$list", listId), ("$excerpt", ids[i]));
        }
        tx.Commit();
    }
}
