namespace Suizhai.Core.Storage;

/// <summary>
/// 记住"从这个网站 / 这个程序上次存到了哪个分类"，下次从同一个地方摘录时，确认窗口默认选它。
/// 网页按域名记（同一个网站的不同文章算一个），其他程序按进程名记。
/// </summary>
public sealed class SourceMemoryStore(Database db)
{
    /// <summary>记忆用的键：有网址时是 "d:域名"，否则是 "p:进程名"；都没有（手动输入）时为 null。</summary>
    public static string? KeyFor(string process, string url)
    {
        if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && uri.Host.Length > 0)
        {
            var host = uri.Host.ToLowerInvariant();
            return "d:" + (host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host);
        }
        return process.Trim().Length > 0 ? "p:" + process.Trim().ToLowerInvariant() : null;
    }

    public void Remember(string key, long categoryId)
    {
        using var conn = db.Open();
        conn.Execute("""
            INSERT INTO source_category_memory (source_key, category_id, updated_at) VALUES ($key, $cat, $now)
            ON CONFLICT (source_key) DO UPDATE SET category_id = excluded.category_id, updated_at = excluded.updated_at
            """, ("$key", key), ("$cat", categoryId), ("$now", Database.ToDb(DateTime.UtcNow)));
    }

    /// <summary>上次的分类；没有记录（或者那个分类已经删了）时为 null。</summary>
    public long? Recall(string key)
    {
        using var conn = db.Open();
        return conn.Scalar("SELECT category_id FROM source_category_memory WHERE source_key = $key", ("$key", key)) is long id ? id : null;
    }
}
