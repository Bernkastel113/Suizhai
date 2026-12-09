using Suizhai.Core.Markup;

namespace Suizhai.Core.Storage;

/// <summary>两条摘录的关系：手动关联的（双向），这条引用了的（[[#…]]），引用了这条的。</summary>
public enum RelationKind { Linked, References, ReferencedBy }

public sealed record RelatedExcerpt(long Id, string Preview, string CategoryName, RelationKind Kind);

/// <summary>
/// 摘录之间的关联（excerpt_links 表，存一行，两边都显示），以及正文、备注里 [[#编号]] 引用形成的关系。
/// 进了回收站的摘录不显示在关联里，恢复后关联还在。
/// </summary>
public sealed class LinkStore(Database db)
{
    /// <summary>关联两条摘录。已经关联过（不管哪个方向）返回 false。</summary>
    public bool Link(long a, long b)
    {
        if (a == b) throw new InvalidOperationException("不能和自己关联。");
        var (lo, hi) = a < b ? (a, b) : (b, a);
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        if (conn.Scalar(tx, "SELECT 1 FROM excerpt_links WHERE (from_id = $a AND to_id = $b) OR (from_id = $b AND to_id = $a)",
                ("$a", lo), ("$b", hi)) is not null) return false;
        if (conn.Scalar(tx, "SELECT COUNT(*) FROM excerpts WHERE id IN ($a, $b) AND deleted_at IS NULL", ("$a", lo), ("$b", hi)) is not long n || n < 2)
            throw new InvalidOperationException("要关联的摘录已不存在。");
        conn.Execute(tx, "INSERT INTO excerpt_links (from_id, to_id, created_at) VALUES ($a, $b, $now)",
            ("$a", lo), ("$b", hi), ("$now", Database.ToDb(DateTime.UtcNow)));
        tx.Commit();
        return true;
    }

    /// <summary>取消关联（两个方向都删）。返回是否删掉了。</summary>
    public bool Unlink(long a, long b)
    {
        using var conn = db.Open();
        return conn.Execute("DELETE FROM excerpt_links WHERE (from_id = $a AND to_id = $b) OR (from_id = $b AND to_id = $a)",
            ("$a", a), ("$b", b)) > 0;
    }

    /// <summary>全部手动关联（导出用）。</summary>
    public IReadOnlyList<(long From, long To)> All()
    {
        using var conn = db.Open();
        using var cmd = conn.Command("SELECT from_id, to_id FROM excerpt_links ORDER BY created_at", null);
        using var r = cmd.ExecuteReader();
        var list = new List<(long, long)>();
        while (r.Read()) list.Add((r.GetInt64(0), r.GetInt64(1)));
        return list;
    }

    /// <summary>和这条有关系的摘录：手动关联的在前，然后是它引用的，最后是引用了它的。只列没有删除的。</summary>
    public IReadOnlyList<RelatedExcerpt> Related(long id)
    {
        using var conn = db.Open();
        var candidates = new List<(long Other, RelationKind Kind)>();
        var seen = new HashSet<long> { id };
        void Queue(long other, RelationKind kind)
        {
            if (seen.Add(other)) candidates.Add((other, kind));
        }

        using (var cmd = conn.Command("""
                   SELECT CASE WHEN from_id = $id THEN to_id ELSE from_id END FROM excerpt_links
                   WHERE from_id = $id OR to_id = $id ORDER BY created_at
                   """, null, ("$id", id)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) Queue(r.GetInt64(0), RelationKind.Linked);

        if (conn.Scalar("SELECT body || char(10) || note FROM excerpts WHERE id = $id", ("$id", id)) is string own)
            foreach (var other in ExcerptRefs.Find(own)) Queue(other, RelationKind.References);

        // 引用了这条的：利用 FTS5 trigram 索引初筛 "[[#<id>"（长度 >= 4），再精确解析避免 #12 误中 #123
        var refPrefix = $"[[#{id}";
        var ftsQuery = $"\"{refPrefix.Replace("\"", "\"\"")}\"";
        using (var cmd = conn.Command("""
                   SELECT e.id, e.body || char(10) || e.note FROM excerpts e
                   WHERE e.id <> $id AND e.deleted_at IS NULL
                     AND e.id IN (SELECT rowid FROM excerpt_fts WHERE excerpt_fts MATCH $fts)
                   ORDER BY e.created_at
                   """, null, ("$id", id), ("$fts", ftsQuery)))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                if (ExcerptRefs.Find(r.GetString(1)).Contains(id)) Queue(r.GetInt64(0), RelationKind.ReferencedBy);

        if (candidates.Count == 0) return [];
        var details = new Dictionary<long, (string Preview, string Category)>();
        foreach (var chunk in candidates.Select(c => c.Other).Chunk(200))
        {
            var args = chunk.Select((cid, idx) => ($"$i{idx}", (object?)cid)).ToArray();
            var placeholders = string.Join(", ", args.Select(a => a.Item1));
            using var cmd = conn.Command($"""
                SELECT e.id, substr(e.body, 1, 300), c.name, (SELECT a.id FROM attachments a WHERE a.excerpt_id = e.id LIMIT 1)
                FROM excerpts e JOIN categories c ON c.id = e.category_id
                WHERE e.id IN ({placeholders}) AND e.deleted_at IS NULL
                """, null, args);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var preview = TextUtil.Preview(LiteMarkdown.ToPlainText(r.GetString(1)), 80);
                if (preview.Length == 0) preview = r.IsDBNull(3) ? "（空白）" : "（图片）";
                details[r.GetInt64(0)] = (preview, r.GetString(2));
            }
        }

        var result = new List<RelatedExcerpt>(candidates.Count);
        foreach (var (other, kind) in candidates)
            if (details.TryGetValue(other, out var d))
                result.Add(new RelatedExcerpt(other, d.Preview, d.Category, kind));
        return result;
    }
}
