using Microsoft.Data.Sqlite;

namespace Suizhai.Core.Storage;

/// <summary>智能视图：起了名字、保存下来的搜索（例如"本月读书"= tag:读书 after:本月），显示在侧栏里。</summary>
public sealed record SavedView(long Id, string Name, string Query);

public sealed class SavedViewStore(Database db)
{
    public IReadOnlyList<SavedView> List()
    {
        using var conn = db.Open();
        using var cmd = conn.Command("SELECT id, name, query FROM saved_views ORDER BY sort_order, id", null);
        using var r = cmd.ExecuteReader();
        var list = new List<SavedView>();
        while (r.Read()) list.Add(new SavedView(r.GetInt64(0), r.GetString(1), r.GetString(2)));
        return list;
    }

    public long Create(string name, string query)
    {
        (name, query) = Validate(name, query);
        using var conn = db.Open();
        try
        {
            return Convert.ToInt64(conn.Scalar("""
                INSERT INTO saved_views (name, query, sort_order, created_at)
                VALUES ($name, $query, (SELECT IFNULL(MAX(sort_order), 0) + 1 FROM saved_views), $now)
                RETURNING id
                """, ("$name", name), ("$query", query), ("$now", Database.ToDb(DateTime.UtcNow))));
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new InvalidOperationException($"已经有名为「{name}」的智能视图。");
        }
    }

    public void Update(long id, string name, string query)
    {
        (name, query) = Validate(name, query);
        using var conn = db.Open();
        try
        {
            if (conn.Execute("UPDATE saved_views SET name = $name, query = $query WHERE id = $id",
                    ("$name", name), ("$query", query), ("$id", id)) == 0)
                throw new InvalidOperationException("这个智能视图已经不存在了。");
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new InvalidOperationException($"已经有名为「{name}」的智能视图。");
        }
    }

    public void Delete(long id)
    {
        using var conn = db.Open();
        conn.Execute("DELETE FROM saved_views WHERE id = $id", ("$id", id));
    }

    static (string, string) Validate(string name, string query)
    {
        name = name.Trim();
        query = query.Trim();
        if (name.Length == 0) throw new InvalidOperationException("名称不能为空。");
        if (name.Length > 50) throw new InvalidOperationException("名称不能超过 50 个字。");
        if (query.Length == 0) throw new InvalidOperationException("搜索条件不能为空。");
        return (name, query);
    }
}
