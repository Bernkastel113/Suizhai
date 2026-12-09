using System.Text;

namespace Suizhai.Core.Search;

/// <summary>
/// 把搜索框里的文字转成 SQL 条件（语法见 <see cref="SearchSyntax"/>）。每个词、每个筛选条件都要满足（AND）。
/// trigram 分词至少需要 3 个字，所以 ≥3 字的词走 FTS5，更短的词（如"缓存"）走 LIKE。
/// </summary>
public static class SearchQuery
{
    public sealed record Part(string Sql, (string Name, object? Value)[] Args);

    /// <summary>要高亮的词（普通搜索词；筛选条件和排除的词不算）。</summary>
    public static List<string> SplitTerms(string? text) => SearchSyntax.HighlightTerms(text);

    /// <param name="alias">excerpts 表在外层查询中的别名。</param>
    /// <param name="nowLocal">解释"本月""7天"这类时间用的当前时间，默认现在。</param>
    /// <param name="sourceKeySql">来源分组键的 SQL 表达式；提供时 from: 也匹配重命名过的来源名称。</param>
    public static List<Part> Build(string? text, string alias = "e", DateTime? nowLocal = null, string? sourceKeySql = null)
    {
        var parts = new List<Part>();
        var now = nowLocal ?? DateTime.Now;
        var tokens = SearchSyntax.Tokenize(text);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var p = $"$q{i}";
            var part = token.Key is null
                ? TextCondition(token.Value, alias, p)
                : FilterCondition(token, alias, p, now, sourceKeySql);
            if (part is null) continue;
            parts.Add(token.Negated ? part with { Sql = $"NOT ({part.Sql})" } : part);
        }
        return parts;
    }

    static Part TextCondition(string term, string alias, string p)
    {
        if (TextUtil.VisibleLength(term) >= 3)
            return new Part($"{alias}.id IN (SELECT rowid FROM excerpt_fts WHERE excerpt_fts MATCH {p})", [(p, FtsPhrase(term))]);
        return new Part(
            $"""
            ({alias}.body LIKE {p} ESCAPE '\' OR {alias}.note LIKE {p} ESCAPE '\' OR {alias}.source_title LIKE {p} ESCAPE '\'
             OR {alias}.translation LIKE {p} ESCAPE '\'
             OR EXISTS (SELECT 1 FROM excerpt_tags et JOIN tags t ON t.id = et.tag_id
                        WHERE et.excerpt_id = {alias}.id AND t.name LIKE {p} ESCAPE '\'))
            """,
            [(p, "%" + EscapeLike(term) + "%")]);
    }

    /// <summary>筛选条件；值为空（还没写完）或认不出来时返回 null，不起作用。</summary>
    static Part? FilterCondition(SearchToken token, string alias, string p, DateTime now, string? sourceKeySql)
    {
        var value = token.Value;
        if (value.Length == 0) return null;
        switch (token.Key)
        {
            case FilterKey.Tag:
                return new Part(
                    $"EXISTS (SELECT 1 FROM excerpt_tags et JOIN tags t ON t.id = et.tag_id WHERE et.excerpt_id = {alias}.id AND t.name = {p} COLLATE NOCASE)",
                    [(p, value)]);

            case FilterKey.In:
                // 分类名称，包括它的子分类
                return new Part(
                    $"""
                    {alias}.category_id IN (SELECT c.id FROM categories c
                        WHERE c.name = {p} COLLATE NOCASE
                           OR c.parent_id IN (SELECT pc.id FROM categories pc WHERE pc.name = {p} COLLATE NOCASE))
                    """,
                    [(p, value)]);

            case FilterKey.From:
                var alias2 = sourceKeySql is null ? "" :
                    $" OR EXISTS (SELECT 1 FROM source_aliases sa WHERE sa.key = {sourceKeySql} AND sa.title LIKE {p} ESCAPE '\\')";
                return new Part(
                    $"({alias}.source_title LIKE {p} ESCAPE '\\' OR {alias}.source_url LIKE {p} ESCAPE '\\' OR {alias}.source_app LIKE {p} ESCAPE '\\'{alias2})",
                    [(p, "%" + EscapeLike(value) + "%")]);

            case FilterKey.Is:
                return SearchSyntax.IsWord(value) switch
                {
                    "star" => new Part($"{alias}.starred_at IS NOT NULL", []),
                    "review" => new Part($"EXISTS (SELECT 1 FROM review_items ri WHERE ri.excerpt_id = {alias}.id)", []),
                    "due" => new Part($"EXISTS (SELECT 1 FROM review_items ri WHERE ri.excerpt_id = {alias}.id AND ri.due_date <= {p})",
                        [(p, Storage.ReviewStore.DateText(now))]),
                    "bilingual" => new Part($"{alias}.translation <> ''", []),
                    _ => null,
                };

            case FilterKey.Color:
                // 用 IS 而不是 =，这样加减号取反 NOT (color_label IS $p) 时 NULL（无色）摘录不会被三值逻辑误排除
                return ColorLabels.Parse(value) is { } color ? new Part($"{alias}.color_label IS {p}", [(p, color)]) : null;

            case FilterKey.Has:
                return SearchSyntax.HasWord(value) switch
                {
                    "note" => new Part($"{alias}.note <> ''", []),
                    "link" => new Part($"{alias}.source_url <> ''", []),
                    "tag" => new Part($"EXISTS (SELECT 1 FROM excerpt_tags et WHERE et.excerpt_id = {alias}.id)", []),
                    "image" => new Part($"EXISTS (SELECT 1 FROM attachments a WHERE a.excerpt_id = {alias}.id)", []),
                    "color" => new Part($"{alias}.color_label IS NOT NULL", []),
                    "translation" => new Part($"{alias}.translation <> ''", []),
                    _ => null,
                };

            case FilterKey.After:
            case FilterKey.Before:
                if (SearchSyntax.ParseDate(value, now) is not { } range) return null;
                // after:2026-03 = 从 3 月 1 日起；before:2026-03 = 3 月 1 日以前
                var bound = Storage.Database.ToDb(range.Start);
                return new Part($"{alias}.created_at {(token.Key == FilterKey.After ? ">=" : "<")} {p}", [(p, bound)]);

            default:
                return null;
        }
    }

    /// <summary>FTS5 短语：整体加双引号，内部双引号写两遍，避免被当成查询语法。</summary>
    public static string FtsPhrase(string term) => "\"" + term.Replace("\"", "\"\"") + "\"";

    public static string EscapeLike(string term)
    {
        var sb = new StringBuilder(term.Length);
        foreach (var c in term)
        {
            if (c is '\\' or '%' or '_') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }
}
