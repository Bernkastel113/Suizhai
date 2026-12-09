using Microsoft.Data.Sqlite;

namespace Suizhai.Core.Storage;

public sealed class CategoryStore(Database db)
{
    public const long InboxId = 1;

    /// <summary>
    /// 分类及其中未删除摘录的数量。收件箱排在最前，然后是顶层分类（按排序），每个顶层分类后面紧跟它的子分类。
    /// </summary>
    public IReadOnlyList<Category> List()
    {
        using var conn = db.Open();
        using var cmd = conn.Command("""
            SELECT c.id, c.name, c.is_inbox, c.parent_id, c.sort_order,
                   (SELECT COUNT(*) FROM excerpts e WHERE e.category_id = c.id AND e.deleted_at IS NULL)
            FROM categories c
            ORDER BY c.is_inbox DESC, c.sort_order, c.name COLLATE NOCASE
            """, null);
        using var r = cmd.ExecuteReader();
        var rows = new List<(long Id, string Name, bool Inbox, long? Parent, int Count)>();
        while (r.Read())
            rows.Add((r.GetInt64(0), r.GetString(1), r.GetInt64(2) != 0, r.IsDBNull(3) ? null : r.GetInt64(3), r.GetInt32(5)));

        var ids = rows.Select(x => x.Id).ToHashSet();
        // 上级分类不存在了（不应该发生）的子分类按顶层处理
        var children = rows.Where(x => x.Parent is { } p && ids.Contains(p)).ToLookup(x => x.Parent!.Value);
        var list = new List<Category>();
        foreach (var top in rows.Where(x => x.Parent is not { } p || !ids.Contains(p)))
        {
            var kids = children[top.Id].ToList();
            list.Add(new Category
            {
                Id = top.Id, Name = top.Name, IsInbox = top.Inbox, Count = top.Count,
                TotalCount = top.Count + kids.Sum(k => k.Count), HasChildren = kids.Count > 0,
            });
            list.AddRange(kids.Select(k => new Category
            {
                Id = k.Id, Name = k.Name, Count = k.Count, TotalCount = k.Count, ParentId = top.Id,
            }));
        }
        return list;
    }

    public int TotalCount()
    {
        using var conn = db.Open();
        return Convert.ToInt32(conn.Scalar("SELECT COUNT(*) FROM excerpts WHERE deleted_at IS NULL"));
    }

    public int TrashCount()
    {
        using var conn = db.Open();
        return Convert.ToInt32(conn.Scalar("SELECT COUNT(*) FROM excerpts WHERE deleted_at IS NOT NULL"));
    }

    /// <summary>新建分类，放在同一级的最后。parentId 不为 null 时建成它的子分类（只能有两级）。</summary>
    public long Create(string name, long? parentId = null)
    {
        name = ValidateName(name);
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        if (parentId is { } p) ValidateParent(conn, tx, p, movingId: null);
        try
        {
            var id = Convert.ToInt64(conn.Scalar(tx, """
                INSERT INTO categories (name, parent_id, sort_order, created_at)
                VALUES ($name, $parent, (SELECT IFNULL(MAX(sort_order), 0) + 1 FROM categories), $now)
                RETURNING id
                """, ("$name", name), ("$parent", parentId), ("$now", Database.ToDb(DateTime.UtcNow))));
            tx.Commit();
            return id;
        }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 2067)
        {
            throw new InvalidOperationException($"已经有名为「{name}」的分类。");
        }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 787)
        {
            throw new InvalidOperationException("上级分类不存在。");
        }
    }

    /// <summary>
    /// 移动分类：放到 parentId 下面（null 表示顶层），排在同一级的第 index 个（超出范围就放到最后）。
    /// 收件箱不能移动；有子分类的分类不能变成子分类（最多两级）。
    /// </summary>
    public void Move(long id, long? parentId, int index)
    {
        if (id == InboxId) throw new InvalidOperationException("收件箱不能移动。");
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        if (conn.Scalar(tx, "SELECT COUNT(*) FROM categories WHERE id = $id", ("$id", id)) is not long n || n == 0)
            throw new InvalidOperationException("分类不存在。");
        if (parentId is { } p)
        {
            ValidateParent(conn, tx, p, movingId: id);
            if (Convert.ToInt64(conn.Scalar(tx, "SELECT COUNT(*) FROM categories WHERE parent_id = $id", ("$id", id))) > 0)
                throw new InvalidOperationException("这个分类下面有子分类，不能再放进别的分类（最多两级）。");
        }

        // 同一级的其他分类按现在的顺序排好，把它插到第 index 个，再依次写回 sort_order
        var siblings = new List<long>();
        using (var cmd = conn.Command(parentId is null
                   ? "SELECT id FROM categories WHERE parent_id IS NULL AND is_inbox = 0 AND id <> $id ORDER BY sort_order, name COLLATE NOCASE"
                   : "SELECT id FROM categories WHERE parent_id = $parent AND id <> $id ORDER BY sort_order, name COLLATE NOCASE", tx,
                   ("$id", id), ("$parent", parentId)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) siblings.Add(r.GetInt64(0));
        siblings.Insert(Math.Clamp(index, 0, siblings.Count), id);

        conn.Execute(tx, "UPDATE categories SET parent_id = $parent WHERE id = $id", ("$parent", parentId), ("$id", id));
        for (var i = 0; i < siblings.Count; i++)
            conn.Execute(tx, "UPDATE categories SET sort_order = $i WHERE id = $id", ("$i", i + 1), ("$id", siblings[i]));
        tx.Commit();
    }

    /// <summary>上级分类必须存在、是顶层分类、不是收件箱，也不能是自己。</summary>
    static void ValidateParent(SqliteConnection conn, SqliteTransaction tx, long parentId, long? movingId)
    {
        if (parentId == movingId) throw new InvalidOperationException("不能放进自己里面。");
        if (parentId == InboxId) throw new InvalidOperationException("收件箱下面不能建子分类。");
        using var cmd = conn.Command("SELECT parent_id FROM categories WHERE id = $id", tx, ("$id", parentId));
        using var r = cmd.ExecuteReader();
        if (!r.Read()) throw new InvalidOperationException("上级分类不存在。");
        if (!r.IsDBNull(0)) throw new InvalidOperationException("子分类下面不能再建分类（最多两级）。");
    }

    public void Rename(long id, string name)
    {
        if (id == InboxId) throw new InvalidOperationException("收件箱不能重命名。");
        name = ValidateName(name);
        using var conn = db.Open();
        try
        {
            if (conn.Execute("UPDATE categories SET name = $name WHERE id = $id", ("$name", name), ("$id", id)) == 0)
                throw new InvalidOperationException("分类不存在。");
        }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 2067)
        {
            throw new InvalidOperationException($"已经有名为「{name}」的分类。");
        }
    }

    /// <summary>删除分类，其中的摘录（包括回收站里的）移回收件箱；它的子分类升为顶层分类，里面的摘录不动。</summary>
    public void Delete(long id)
    {
        if (id == InboxId) throw new InvalidOperationException("收件箱不能删除。");
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        conn.Execute(tx, "UPDATE excerpts SET category_id = $inbox WHERE category_id = $id", ("$inbox", InboxId), ("$id", id));
        conn.Execute(tx, "UPDATE categories SET parent_id = NULL WHERE parent_id = $id", ("$id", id));
        conn.Execute(tx, "DELETE FROM categories WHERE id = $id", ("$id", id));
        tx.Commit();
    }

    static string ValidateName(string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new InvalidOperationException("分类名称不能为空。");
        if (name.Length > 50) throw new InvalidOperationException("分类名称不能超过 50 个字。");
        return name;
    }
}
