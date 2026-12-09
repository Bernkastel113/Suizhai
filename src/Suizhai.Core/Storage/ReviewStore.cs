using System.Globalization;
using Microsoft.Data.Sqlite;
using Suizhai.Core.Review;

namespace Suizhai.Core.Storage;

/// <summary>
/// 回顾计划（review_items 表）。下次复习日期按本地日期存成 yyyy-MM-dd，可以直接按字符串比较。
/// 摘录进了回收站时计划保留（恢复后接着回顾），只是不出现在待复习里；彻底删除时随摘录一起删掉。
/// </summary>
public sealed class ReviewStore(Database db)
{
    internal static string DateText(DateTime localDate) => localDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    static DateTime ParseDate(string text) => DateTime.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>加入回顾，当天就可以复习一次。已经在回顾里的不变。返回新加入的条数。</summary>
    public int Add(IReadOnlyCollection<long> ids, DateTime today)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var n = ids.Sum(id => conn.Execute(tx, """
            INSERT OR IGNORE INTO review_items (excerpt_id, due_date, interval_days, reviews)
            SELECT id, $due, 0, 0 FROM excerpts WHERE id = $id
            """, ("$id", id), ("$due", DateText(today))));
        tx.Commit();
        return n;
    }

    /// <summary>移出回顾，返回移出前的计划（撤销用）。</summary>
    public IReadOnlyList<ReviewItem> Remove(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return [];
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var before = GetInTransaction(conn, tx, ids);
        foreach (var id in ids) conn.Execute(tx, "DELETE FROM review_items WHERE excerpt_id = $id", ("$id", id));
        tx.Commit();
        return before;
    }

    /// <summary>把计划原样放回去（撤销"移出回顾"、撤销一次复习）。</summary>
    public void Restore(IReadOnlyList<ReviewItem> items)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        foreach (var item in items)
            conn.Execute(tx, """
                INSERT INTO review_items (excerpt_id, due_date, interval_days, reviews, last_reviewed_at)
                SELECT $id, $due, $interval, $reviews, $last FROM excerpts WHERE id = $id
                ON CONFLICT (excerpt_id) DO UPDATE SET due_date = excluded.due_date, interval_days = excluded.interval_days,
                    reviews = excluded.reviews, last_reviewed_at = excluded.last_reviewed_at
                """, ("$id", item.ExcerptId), ("$due", DateText(item.Due)), ("$interval", item.IntervalDays), ("$reviews", item.Reviews),
                ("$last", item.LastReviewedAt is { } t ? Database.ToDb(t) : null));
        tx.Commit();
    }

    public IReadOnlyList<ReviewItem> Get(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return [];
        using var conn = db.Open();
        return GetInTransaction(conn, null, ids);
    }

    static List<ReviewItem> GetInTransaction(SqliteConnection conn, SqliteTransaction? tx, IReadOnlyCollection<long> ids)
    {
        var list = new List<ReviewItem>();
        foreach (var chunk in ids.Distinct().Chunk(400))
        {
            var args = chunk.Select((id, i) => ($"$i{i}", (object?)id)).ToArray();
            var placeholders = string.Join(", ", args.Select(a => a.Item1));
            using var cmd = conn.Command($"SELECT excerpt_id, due_date, interval_days, reviews, last_reviewed_at FROM review_items WHERE excerpt_id IN ({placeholders})", tx, args);
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(Read(r));
        }
        return list;
    }

    public ReviewItem? Get(long id) => Get([id]).FirstOrDefault();

    public bool Contains(long id) => Get(id) is not null;

    /// <summary>在回顾里、没有删除的摘录数。</summary>
    public int Count()
    {
        using var conn = db.Open();
        return Convert.ToInt32(conn.Scalar("""
            SELECT COUNT(*) FROM review_items ri JOIN excerpts e ON e.id = ri.excerpt_id WHERE e.deleted_at IS NULL
            """));
    }

    /// <summary>今天该复习的（下次日期不晚于今天），先到期的在前。</summary>
    public IReadOnlyList<long> Due(DateTime today, int? limit = null)
    {
        using var conn = db.Open();
        using var cmd = conn.Command($"""
            SELECT ri.excerpt_id FROM review_items ri JOIN excerpts e ON e.id = ri.excerpt_id
            WHERE e.deleted_at IS NULL AND ri.due_date <= $today
            ORDER BY ri.due_date, ri.interval_days, ri.excerpt_id
            {(limit is { } n ? $"LIMIT {Math.Max(1, n)}" : "")}
            """, null, ("$today", DateText(today)));
        using var r = cmd.ExecuteReader();
        var list = new List<long>();
        while (r.Read()) list.Add(r.GetInt64(0));
        return list;
    }

    public int DueCount(DateTime today)
    {
        using var conn = db.Open();
        return Convert.ToInt32(conn.Scalar("""
            SELECT COUNT(*) FROM review_items ri JOIN excerpts e ON e.id = ri.excerpt_id
            WHERE e.deleted_at IS NULL AND ri.due_date <= $today
            """, ("$today", DateText(today))));
    }

    /// <summary>最近一次复习之后，下一批到期的日期（没有待复习的时候告诉用户下次是哪天）。</summary>
    public DateTime? NextDueAfter(DateTime today)
    {
        using var conn = db.Open();
        return conn.Scalar("""
            SELECT MIN(ri.due_date) FROM review_items ri JOIN excerpts e ON e.id = ri.excerpt_id
            WHERE e.deleted_at IS NULL AND ri.due_date > $today
            """, ("$today", DateText(today))) is string s ? ParseDate(s) : null;
    }

    /// <summary>记下一次复习的结果，返回复习之前的计划（撤销用）。"不再回顾"直接移出。不在回顾里时返回 null。</summary>
    public ReviewItem? Record(long id, ReviewOutcome outcome, DateTime today)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var before = GetInTransaction(conn, tx, [id]).FirstOrDefault();
        if (before is null) return null;
        if (outcome == ReviewOutcome.Stop)
        {
            conn.Execute(tx, "DELETE FROM review_items WHERE excerpt_id = $id", ("$id", id));
            tx.Commit();
            return before;
        }
        var interval = SpacedReview.NextInterval(before.IntervalDays, outcome);
        conn.Execute(tx, """
            UPDATE review_items SET due_date = $due, interval_days = $interval, reviews = reviews + 1, last_reviewed_at = $now
            WHERE excerpt_id = $id
            """, ("$due", DateText(today.AddDays(interval))), ("$interval", interval), ("$now", Database.ToDb(DateTime.UtcNow)), ("$id", id));
        tx.Commit();
        return before;
    }

    static ReviewItem Read(SqliteDataReader r) => new(r.GetInt64(0), ParseDate(r.GetString(1)), r.GetInt32(2), r.GetInt32(3),
        r.IsDBNull(4) ? null : Database.FromDb(r.GetString(4)));
}
