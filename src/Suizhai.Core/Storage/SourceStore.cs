using Microsoft.Data.Sqlite;

namespace Suizhai.Core.Storage;

/// <summary>来源分组、自定义重命名、合并与拆分（独立管理 source_aliases 与来源聚合查询）。</summary>
public sealed class SourceStore(Database db)
{
    /// <summary>
    /// 摘录自己的来源键：有网页链接时按链接（去掉 # 后面的部分和末尾的 /），否则按进程名 + 窗口标题；
    /// 两者都没有（手动输入）时为空字符串，不归入任何来源。
    /// </summary>
    internal const string RawSourceKeySql = """
        (CASE
            WHEN e.source_url <> '' THEN 'u:' || rtrim(CASE WHEN instr(e.source_url, '#') > 0
                                                            THEN substr(e.source_url, 1, instr(e.source_url, '#') - 1)
                                                            ELSE e.source_url END, '/')
            WHEN e.source_title <> '' THEN 't:' || e.source_process || char(31) || e.source_title
            ELSE ''
         END)
        """;

    /// <summary>
    /// 来源分组键：自己的来源键被合并到别的来源时，用合并后的那个（合并只记一层，合并时已经把链条展平）。
    /// </summary>
    internal const string SourceKeySql = $"""
        IFNULL((SELECT sa.merged_into FROM source_aliases sa WHERE sa.key = {RawSourceKeySql}), {RawSourceKeySql})
        """;

    static string GroupSelect(string extraCondition = "") => $"""
        SELECT k, COUNT(*), MAX(created_at),
               MAX(CASE WHEN source_title <> '' THEN created_at || char(30) || source_app || char(30) || source_title END),
               MAX(CASE WHEN source_url <> '' THEN created_at || char(30) || source_url END),
               (SELECT sa.title FROM source_aliases sa WHERE sa.key = k),
               (SELECT COUNT(*) FROM source_aliases sa WHERE sa.merged_into = k)
        FROM (SELECT {SourceKeySql} AS k, e.id, e.created_at, e.source_title, e.source_app, e.source_url
              FROM excerpts e WHERE e.deleted_at IS NULL {extraCondition})
        """;

    static readonly string SourceGroupSelect = GroupSelect();

    /// <summary>最近在读：sinceUtc 以后摘录过的来源，按这段时间里的摘录数从多到少。</summary>
    public IReadOnlyList<SourceGroup> SourceGroupsSince(DateTime sinceUtc, int limit)
    {
        using var conn = db.Open();
        using var cmd = conn.Command($"""
            {GroupSelect("AND e.created_at >= $since")}
            WHERE k <> ''
            GROUP BY k
            ORDER BY COUNT(*) DESC, MAX(created_at) DESC
            LIMIT {Math.Max(1, limit)}
            """, null, ("$since", Database.ToDb(sinceUtc)));
        using var r = cmd.ExecuteReader();
        var list = new List<SourceGroup>();
        while (r.Read()) list.Add(ReadSourceGroup(r));
        return list;
    }

    /// <summary>按来源分组的未删除摘录，最近摘录过的在前。只列出至少 minCount 条的来源。</summary>
    public IReadOnlyList<SourceGroup> SourceGroups(int minCount = 2, int? limit = null)
    {
        using var conn = db.Open();
        using var cmd = conn.Command($"""
            {SourceGroupSelect}
            WHERE k <> ''
            GROUP BY k
            HAVING COUNT(*) >= $min
            ORDER BY MAX(created_at) DESC, MAX(id) DESC
            {(limit is { } n ? $"LIMIT {Math.Max(1, n)}" : "")}
            """, null, ("$min", minCount));
        using var r = cmd.ExecuteReader();
        var list = new List<SourceGroup>();
        while (r.Read()) list.Add(ReadSourceGroup(r));
        return list;
    }

    /// <summary>某条摘录所属的来源，以及这个来源下未删除的摘录数。手动输入、没有来源的返回 null。</summary>
    public SourceGroup? SourceGroupOf(long id)
    {
        using var conn = db.Open();
        if (conn.Scalar($"SELECT {SourceKeySql} FROM excerpts e WHERE e.id = $id", ("$id", id)) is not string key || key.Length == 0)
            return null;
        return SourceGroupByKey(conn, key);
    }

    /// <summary>按键查来源；这个来源下已经没有未删除的摘录时返回 null。</summary>
    public SourceGroup? SourceGroupByKey(string key)
    {
        using var conn = db.Open();
        return SourceGroupByKey(conn, key);
    }

    static SourceGroup? SourceGroupByKey(SqliteConnection conn, string key)
    {
        using var cmd = conn.Command($"""
            {SourceGroupSelect}
            WHERE k = $key
            GROUP BY k
            """, null, ("$key", key));
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadSourceGroup(r) : null;
    }

    static SourceGroup ReadSourceGroup(SqliteDataReader r)
    {
        var titled = r.IsDBNull(3) ? ["", "", ""] : r.GetString(3).Split('\u001e', 3);
        var url = r.IsDBNull(4) ? "" : r.GetString(4).Split('\u001e', 2)[1];
        return new SourceGroup(r.GetString(0), titled[2], titled[1], url, r.GetInt32(1), Database.FromDb(r.GetString(2)),
            r.IsDBNull(5) ? null : r.GetString(5), r.GetInt32(6));
    }

    /// <summary>给来源起一个自定义名称；title 为空时恢复自动名称。</summary>
    public void RenameSource(string key, string? title)
    {
        if (string.IsNullOrEmpty(key)) throw new InvalidOperationException("手动输入的内容没有来源，不能重命名。");
        title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        if (title?.Length > 200) throw new InvalidOperationException("名称不能超过 200 个字。");
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        conn.Execute(tx, """
            INSERT INTO source_aliases (key, title) VALUES ($key, $title)
            ON CONFLICT (key) DO UPDATE SET title = excluded.title
            """, ("$key", key), ("$title", title));
        DeleteEmptyAliases(conn, tx);
        tx.Commit();
    }

    /// <summary>
    /// 把来源 fromKey 合并到 intoKey：它的摘录（包括以后同一来源新存的）都归到 intoKey 下，显示 intoKey 的名称。
    /// 已经合并进 fromKey 的来源一起转过去，合并关系始终只有一层。
    /// </summary>
    public void MergeSource(string fromKey, string intoKey)
    {
        if (string.IsNullOrEmpty(fromKey) || string.IsNullOrEmpty(intoKey)) throw new InvalidOperationException("手动输入的内容没有来源，不能合并。");
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        // 目标本身已经合并到别处时，合并到它最终所在的来源
        if (conn.Scalar(tx, "SELECT merged_into FROM source_aliases WHERE key = $k", ("$k", intoKey)) is string root) intoKey = root;
        if (fromKey == intoKey) throw new InvalidOperationException("不能合并到自己。");
        conn.Execute(tx, """
            INSERT INTO source_aliases (key, merged_into) VALUES ($from, $into)
            ON CONFLICT (key) DO UPDATE SET merged_into = excluded.merged_into
            """, ("$from", fromKey), ("$into", intoKey));
        conn.Execute(tx, "UPDATE source_aliases SET merged_into = $into WHERE merged_into = $from", ("$into", intoKey), ("$from", fromKey));
        tx.Commit();
    }

    /// <summary>取消所有合并进这个来源的来源，它们恢复成各自独立的来源。返回拆出来的来源数。</summary>
    public int SplitSource(string key)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var n = conn.Execute(tx, "UPDATE source_aliases SET merged_into = NULL WHERE merged_into = $key", ("$key", key));
        DeleteEmptyAliases(conn, tx);
        tx.Commit();
        return n;
    }

    /// <summary>有自定义名称的来源：分组键 → 名称（笔记同步用）。</summary>
    public IReadOnlyDictionary<string, string> SourceTitleOverrides()
    {
        using var conn = db.Open();
        using var cmd = conn.Command("SELECT key, title FROM source_aliases WHERE title IS NOT NULL AND merged_into IS NULL", null);
        using var r = cmd.ExecuteReader();
        var map = new Dictionary<string, string>();
        while (r.Read()) map[r.GetString(0)] = r.GetString(1);
        return map;
    }

    static void DeleteEmptyAliases(SqliteConnection conn, SqliteTransaction tx) =>
        conn.Execute(tx, "DELETE FROM source_aliases WHERE title IS NULL AND merged_into IS NULL");
}
