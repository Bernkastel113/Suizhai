using Microsoft.Data.Sqlite;
using Suizhai.Core.Search;

namespace Suizhai.Core.Storage;

/// <summary>摘录只读查询、筛选排序、统计计数与导出全量读取。</summary>
public sealed class ExcerptQueryStore(Database db)
{
    internal const string FullColumns = """
        e.id, e.body, e.note, e.category_id, c.name, e.source_app, e.source_process, e.source_title,
        e.source_url, e.capture_method, e.created_at, e.updated_at, e.deleted_at,
        (SELECT group_concat(t.name, char(31)) FROM excerpt_tags et JOIN tags t ON t.id = et.tag_id WHERE et.excerpt_id = e.id),
        e.starred_at, e.color_label, e.translation
        """;

    /// <summary>FullColumns 的列数（后面再接别的列时从这里开始数）。</summary>
    internal const int FullColumnCount = 17;

    public Excerpt? Get(long id)
    {
        using var conn = db.Open();
        using var cmd = conn.Command($"SELECT {FullColumns} FROM excerpts e JOIN categories c ON c.id = e.category_id WHERE e.id = $id", null, ("$id", id));
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadFull(r) : null;
    }

    /// <summary>未删除的摘录中正文相同（忽略首尾空白和换行风格）的那条。</summary>
    public DuplicateInfo? FindDuplicate(string body, long? excludeId = null)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var conn = db.Open();
        using var cmd = conn.Command("""
            SELECT e.id, c.name, e.created_at FROM excerpts e JOIN categories c ON c.id = e.category_id
            WHERE e.content_hash = $hash AND e.deleted_at IS NULL AND ($exclude IS NULL OR e.id <> $exclude)
            ORDER BY e.created_at DESC LIMIT 1
            """, null, ("$hash", TextUtil.ContentHash(body)), ("$exclude", excludeId));
        using var r = cmd.ExecuteReader();
        return r.Read() ? new DuplicateInfo(r.GetInt64(0), r.GetString(1), Database.FromDb(r.GetString(2))) : null;
    }

    public IReadOnlyList<ExcerptSummary> Query(ExcerptFilter filter)
    {
        var (where, args) = BuildWhere(filter);
        return QuerySummaries(where, args, $"{(filter.StarredFirst ? "(e.starred_at IS NULL), " : "")}{OrderBy(filter)}, e.id DESC", filter.Limit);
    }

    List<ExcerptSummary> QuerySummaries(string where, (string, object?)[] args, string orderBy, int? limit)
    {
        using var conn = db.Open();
        using var cmd = conn.Command($"""
            SELECT e.id, substr(e.body, 1, 400), e.note, c.name, e.source_app, e.source_title, e.created_at, e.deleted_at,
                   (SELECT group_concat(t.name, ' · ') FROM excerpt_tags et JOIN tags t ON t.id = et.tag_id WHERE et.excerpt_id = e.id),
                   e.starred_at IS NOT NULL, e.updated_at, e.color_label,
                   (SELECT a.hash || '.' || a.kind FROM attachments a WHERE a.excerpt_id = e.id ORDER BY a.id LIMIT 1),
                   length(e.translation) > 0
            FROM excerpts e JOIN categories c ON c.id = e.category_id
            WHERE {where}
            ORDER BY {orderBy}
            {(limit is { } n ? $"LIMIT {Math.Max(1, n)}" : "")}
            """, null, args);
        using var r = cmd.ExecuteReader();
        var list = new List<ExcerptSummary>();
        while (r.Read())
        {
            list.Add(new ExcerptSummary
            {
                Id = r.GetInt64(0),
                Preview = TextUtil.Preview(Markup.LiteMarkdown.ToPlainText(r.GetString(1))),
                Note = r.GetString(2),
                CategoryName = r.GetString(3),
                SourceApp = r.GetString(4),
                SourceTitle = r.GetString(5),
                CreatedAt = Database.FromDb(r.GetString(6)),
                DeletedAt = r.IsDBNull(7) ? null : Database.FromDb(r.GetString(7)),
                Tags = r.IsDBNull(8) ? "" : r.GetString(8),
                Starred = r.GetInt64(9) != 0,
                UpdatedAt = Database.FromDb(r.GetString(10)),
                ColorLabel = r.IsDBNull(11) ? null : r.GetInt32(11),
                Thumbnail = r.IsDBNull(12) ? null : r.GetString(12),
                HasTranslation = r.GetInt64(13) != 0,
            });
        }
        return list;
    }

    /// <summary>符合条件的条数（侧栏里智能视图的数量），不读内容，比 Query 再数快得多。</summary>
    public int Count(ExcerptFilter filter)
    {
        var (where, args) = BuildWhere(filter);
        using var conn = db.Open();
        return Convert.ToInt32(conn.Scalar($"SELECT COUNT(*) FROM excerpts e WHERE {where}", args));
    }

    /// <summary>未删除的双语摘录数量（概览统计用）。</summary>
    public int BilingualCount()
    {
        using var conn = db.Open();
        return Convert.ToInt32(conn.Scalar("SELECT COUNT(*) FROM excerpts WHERE deleted_at IS NULL AND length(translation) > 0"));
    }

    /// <summary>一条摘录的列表信息（自动保存后只更新列表里这一行用）；不存在返回 null。</summary>
    public ExcerptSummary? Summary(long id) => QuerySummaries("e.id = $one", [("$one", id)], "e.id", null).FirstOrDefault();

    /// <summary>导出用：按筛选条件取完整内容，按保存时间正序。</summary>
    public IReadOnlyList<Excerpt> QueryFull(ExcerptFilter filter)
    {
        var (where, args) = BuildWhere(filter);
        using var conn = db.Open();
        using var cmd = conn.Command($"""
            SELECT {FullColumns} FROM excerpts e JOIN categories c ON c.id = e.category_id
            WHERE {where} ORDER BY e.created_at, e.id
            """, null, args);
        using var r = cmd.ExecuteReader();
        var list = new List<Excerpt>();
        while (r.Read()) list.Add(ReadFull(r));
        return list;
    }

    /// <summary>笔记同步用：全部未删除的摘录（完整内容）及其来源分组键，按保存时间正序。</summary>
    public IReadOnlyList<(string SourceKey, Excerpt Excerpt)> AllWithSourceKeys()
    {
        using var conn = db.Open();
        using var cmd = conn.Command($"""
            SELECT {FullColumns}, {SourceStore.SourceKeySql}
            FROM excerpts e JOIN categories c ON c.id = e.category_id
            WHERE e.deleted_at IS NULL ORDER BY e.created_at, e.id
            """, null);
        using var r = cmd.ExecuteReader();
        var list = new List<(string, Excerpt)>();
        while (r.Read()) list.Add((r.GetString(FullColumnCount), ReadFull(r)));
        return list;
    }

    /// <summary>全部摘录（包括回收站里的）的编号和正文：2.1 升级时检查哪些正文的显示会变。</summary>
    public List<(long Id, string Body)> AllBodies()
    {
        using var conn = db.Open();
        using var cmd = conn.Command("SELECT id, body FROM excerpts ORDER BY id", null);
        using var r = cmd.ExecuteReader();
        var list = new List<(long, string)>();
        while (r.Read()) list.Add((r.GetInt64(0), r.GetString(1)));
        return list;
    }

    /// <summary>概览的摘录日历：sinceUtc 以后每天（本地日期）保存了多少条（没有删除的）。</summary>
    public IReadOnlyDictionary<DateTime, int> DailyCounts(DateTime sinceUtc)
    {
        using var conn = db.Open();
        using var cmd = conn.Command("SELECT created_at FROM excerpts WHERE deleted_at IS NULL AND created_at >= $since", null,
            ("$since", Database.ToDb(sinceUtc)));
        using var r = cmd.ExecuteReader();
        var map = new Dictionary<DateTime, int>();
        while (r.Read())
        {
            var day = Database.FromDb(r.GetString(0)).ToLocalTime().Date;
            map[day] = map.GetValueOrDefault(day) + 1;
        }
        return map;
    }

    /// <summary>sinceUtc 以后保存、没有删除的摘录数。</summary>
    public int CountSince(DateTime sinceUtc)
    {
        using var conn = db.Open();
        return Convert.ToInt32(conn.Scalar("SELECT COUNT(*) FROM excerpts WHERE deleted_at IS NULL AND created_at >= $since",
            ("$since", Database.ToDb(sinceUtc))));
    }

    /// <summary>回顾用：未删除摘录的 id 和保存时间（UTC）。</summary>
    public IReadOnlyList<(long Id, DateTime CreatedAt)> AllDates()
    {
        using var conn = db.Open();
        using var cmd = conn.Command("SELECT id, created_at FROM excerpts WHERE deleted_at IS NULL", null);
        using var r = cmd.ExecuteReader();
        var list = new List<(long, DateTime)>();
        while (r.Read()) list.Add((r.GetInt64(0), Database.FromDb(r.GetString(1))));
        return list;
    }

    static string OrderBy(ExcerptFilter filter) => filter.Sort switch
    {
        ExcerptSort.Created => "e.created_at DESC",
        ExcerptSort.Updated => "e.updated_at DESC",
        ExcerptSort.Source => $"({SourceStore.SourceKeySql} = '') , IFNULL(NULLIF(e.source_title, ''), e.source_url) COLLATE NOCASE, e.created_at DESC",
        ExcerptSort.Length => "length(e.body) DESC",
        _ => filter.Trash ? "e.deleted_at DESC" : filter.Starred ? "e.starred_at DESC" : "e.created_at DESC",
    };

    static (string Where, (string, object?)[] Args) BuildWhere(ExcerptFilter filter)
    {
        var conditions = new List<string> { filter.Trash ? "e.deleted_at IS NOT NULL" : "e.deleted_at IS NULL" };
        var args = new List<(string, object?)>();
        if (filter.CategoryId is { } cat)
        {
            conditions.Add("e.category_id IN (SELECT id FROM categories WHERE id = $cat OR parent_id = $cat)");
            args.Add(("$cat", cat));
        }
        if (filter.Tag is { } tag)
        {
            conditions.Add("EXISTS (SELECT 1 FROM excerpt_tags et JOIN tags t ON t.id = et.tag_id WHERE et.excerpt_id = e.id AND t.name = $tag)");
            args.Add(("$tag", tag));
        }
        if (filter.Starred) conditions.Add("e.starred_at IS NOT NULL");
        if (filter.InReview) conditions.Add("EXISTS (SELECT 1 FROM review_items ri WHERE ri.excerpt_id = e.id)");
        if (filter.Source is { } source)
        {
            conditions.Add($"{SourceStore.SourceKeySql} = $source");
            args.Add(("$source", source));
        }
        foreach (var part in SearchQuery.Build(filter.Search, sourceKeySql: SourceStore.SourceKeySql))
        {
            conditions.Add(part.Sql);
            args.AddRange(part.Args);
        }
        return (string.Join(" AND ", conditions), args.ToArray());
    }

    internal static Excerpt ReadFull(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        Body = r.GetString(1),
        Note = r.GetString(2),
        CategoryId = r.GetInt64(3),
        CategoryName = r.GetString(4),
        SourceApp = r.GetString(5),
        SourceProcess = r.GetString(6),
        SourceTitle = r.GetString(7),
        SourceUrl = r.GetString(8),
        CaptureMethod = r.GetString(9),
        CreatedAt = Database.FromDb(r.GetString(10)),
        UpdatedAt = Database.FromDb(r.GetString(11)),
        DeletedAt = r.IsDBNull(12) ? null : Database.FromDb(r.GetString(12)),
        Tags = r.IsDBNull(13) ? [] : r.GetString(13).Split('\u001f'),
        StarredAt = r.IsDBNull(14) ? null : Database.FromDb(r.GetString(14)),
        ColorLabel = r.IsDBNull(15) ? null : r.GetInt32(15),
        Translation = r.GetString(16),
    };
}
