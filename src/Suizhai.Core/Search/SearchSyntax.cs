using System.Globalization;
using System.Text;

namespace Suizhai.Core.Search;

public enum FilterKey { Tag, In, From, Is, Has, After, Before, Color }

/// <summary>
/// 搜索框里的一个词。Key 为 null 时是普通的搜索词（Value 是要找的文字，带引号的是完整短语）；
/// 否则是筛选条件，例如 tag:读书。Negated 表示前面有减号（排除）。Start、Length 是它在原文里的位置。
/// </summary>
public sealed record SearchToken(int Start, int Length, FilterKey? Key, string Value, bool Negated, bool Quoted)
{
    public bool IsFilter => Key is not null;
}

/// <summary>
/// 搜索语法：
/// <code>
/// 缓存 击穿          同时包含两个词
/// "逻辑过期"          完整短语（可以包含空格）
/// -广告              不包含
/// tag:读书 / 标签:读书        带这个标签
/// in:技术 / 分类:技术          在这个分类（包括它的子分类）
/// from:知乎 / 来源:知乎        来源标题、网址或程序名包含
/// is:star  is:review  is:due  星标 / 在回顾中 / 今天该复习
/// has:note has:link has:tag has:image has:color   有备注 / 有链接 / 有标签 / 有图片 / 有颜色标签
/// color:红 / 颜色:红           颜色标签（红、橙、黄、绿、蓝，也可以写 1–5）
/// after:2026-01  before:2026-06-15  after:本月  after:7天     保存时间
/// </code>
/// 冒号也可以写成中文的"："。筛选条件前面也可以加减号（-tag:待办）。
/// 写了前缀但还没写值的（例如正在输入的 "tag:"）先不起作用。
/// </summary>
public static class SearchSyntax
{
    static readonly Dictionary<string, FilterKey> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tag"] = FilterKey.Tag, ["标签"] = FilterKey.Tag,
        ["in"] = FilterKey.In, ["分类"] = FilterKey.In,
        ["from"] = FilterKey.From, ["来源"] = FilterKey.From,
        ["is"] = FilterKey.Is,
        ["has"] = FilterKey.Has,
        ["after"] = FilterKey.After,
        ["before"] = FilterKey.Before,
        ["color"] = FilterKey.Color, ["颜色"] = FilterKey.Color,
    };

    public static IReadOnlyList<SearchToken> Tokenize(string? text)
    {
        var tokens = new List<SearchToken>();
        if (string.IsNullOrEmpty(text)) return tokens;
        var i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i])) { i++; continue; }
            var start = i;
            var negated = false;
            if (text[i] == '-' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]))
            {
                negated = true;
                i++;
            }

            // 前缀：tag: 或 tag：（只认识的前缀才算，像 http://… 这样的仍然是普通词）
            FilterKey? key = null;
            var colon = -1;
            for (var j = i; j < text.Length && !char.IsWhiteSpace(text[j]) && text[j] != '"'; j++)
            {
                if (text[j] is ':' or '：') { colon = j; break; }
            }
            if (colon > i && Keys.TryGetValue(text[i..colon], out var k))
            {
                key = k;
                i = colon + 1;
            }

            string value;
            var quoted = false;
            if (i < text.Length && text[i] == '"')
            {
                var close = text.IndexOf('"', i + 1);
                value = close < 0 ? text[(i + 1)..] : text[(i + 1)..close];
                i = close < 0 ? text.Length : close + 1;
                quoted = true;
            }
            else
            {
                var end = i;
                while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
                value = text[i..end];
                i = end;
            }
            value = value.Trim();
            // 单独一个减号、空引号：忽略
            if (key is null && value.Length == 0) continue;
            tokens.Add(new SearchToken(start, i - start, key, value, negated, quoted));
        }
        return tokens;
    }

    /// <summary>要高亮的词：普通搜索词里不带减号的那些（筛选条件、排除的词不高亮）。</summary>
    public static List<string> HighlightTerms(string? text) =>
        Tokenize(text).Where(t => !t.IsFilter && !t.Negated).Select(t => t.Value).Distinct().ToList();

    /// <summary>从搜索文字里去掉一个词（点筛选胶囊上的 ×）。</summary>
    public static string Remove(string text, SearchToken token)
    {
        var result = text.Remove(token.Start, Math.Min(token.Length, text.Length - token.Start));
        return CollapseSpaces(result);
    }

    /// <summary>在搜索文字后面加一个筛选条件（已经有同样的就不重复加）。</summary>
    public static string Append(string text, string condition)
    {
        if (Tokenize(text).Any(t => string.Equals(text.Substring(t.Start, t.Length), condition, StringComparison.OrdinalIgnoreCase)))
            return text;
        return CollapseSpaces((text.TrimEnd() + " " + condition).Trim());
    }

    static string CollapseSpaces(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Trim())
        {
            if (c == ' ' && sb.Length > 0 && sb[^1] == ' ') continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>筛选胶囊上显示的文字，例如"标签：读书"、"不含：广告"、"保存于 2026-01 之后"。</summary>
    public static string Describe(SearchToken token)
    {
        var not = token.Negated ? "不" : "";
        return token.Key switch
        {
            null => $"不含：{token.Value}",
            FilterKey.Tag => $"{(token.Negated ? "不带标签" : "标签")}：{token.Value}",
            FilterKey.In => $"{(token.Negated ? "不在分类" : "分类")}：{token.Value}",
            FilterKey.From => $"{(token.Negated ? "来源不含" : "来源")}：{token.Value}",
            FilterKey.Is => IsWord(token.Value) switch
            {
                "star" => not + "带星标",
                "review" => token.Negated ? "不在回顾中" : "在回顾中",
                "due" => token.Negated ? "今天不用复习" : "今天该复习",
                "bilingual" => token.Negated ? "不是双语" : "双语对照",
                _ => $"is:{token.Value}",
            },
            FilterKey.Color => ColorLabels.Parse(token.Value) is { } c
                ? $"{(token.Negated ? "不是" : "颜色：")}{ColorLabels.Name(c)}{(token.Negated ? "色" : "")}"
                : $"color:{token.Value}",
            FilterKey.Has => HasWord(token.Value) switch
            {
                "note" => token.Negated ? "没有备注" : "有备注",
                "link" => token.Negated ? "没有链接" : "有链接",
                "tag" => token.Negated ? "没有标签" : "有标签",
                "image" => token.Negated ? "没有图片" : "有图片",
                "color" => token.Negated ? "没有颜色标签" : "有颜色标签",
                "translation" => token.Negated ? "没有译文" : "有译文",
                _ => $"has:{token.Value}",
            },
            FilterKey.After => token.Negated ? $"不在 {token.Value} 之后保存" : $"{token.Value} 之后保存",
            FilterKey.Before => token.Negated ? $"不在 {token.Value} 之前保存" : $"{token.Value} 之前保存",
            _ => token.Value,
        };
    }

    internal static string IsWord(string value) => value.ToLowerInvariant() switch
    {
        "star" or "starred" or "星标" => "star",
        "review" or "回顾" => "review",
        "due" or "待复习" or "复习" => "due",
        "bilingual" or "双语" => "bilingual",
        _ => value,
    };

    internal static string HasWord(string value) => value.ToLowerInvariant() switch
    {
        "note" or "备注" => "note",
        "link" or "url" or "链接" => "link",
        "tag" or "tags" or "标签" => "tag",
        "image" or "img" or "图片" => "image",
        "color" or "颜色" => "color",
        "translation" or "trans" or "译文" => "translation",
        _ => value,
    };

    /// <summary>
    /// 时间范围的起点和终点（本地时间，终点不含）。支持 2026、2026-03、2026-03-15（也可以用 / 或 .）、
    /// 今天、昨天、本周、上周、本月、上月、今年、去年，以及 7天 / 7d（最近 7 天）。认不出来返回 null。
    /// </summary>
    public static (DateTime Start, DateTime End)? ParseDate(string value, DateTime nowLocal)
    {
        var today = nowLocal.Date;
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var monthStart = new DateTime(today.Year, today.Month, 1);
        switch (value.Trim().ToLowerInvariant())
        {
            case "今天" or "today": return (today, today.AddDays(1));
            case "昨天" or "yesterday": return (today.AddDays(-1), today);
            case "本周" or "这周" or "week": return (weekStart, weekStart.AddDays(7));
            case "上周": return (weekStart.AddDays(-7), weekStart);
            case "本月" or "这个月" or "month": return (monthStart, monthStart.AddMonths(1));
            case "上月" or "上个月": return (monthStart.AddMonths(-1), monthStart);
            case "今年" or "year": return (new DateTime(today.Year, 1, 1), new DateTime(today.Year + 1, 1, 1));
            case "去年": return (new DateTime(today.Year - 1, 1, 1), new DateTime(today.Year, 1, 1));
        }
        var v = value.Trim();
        if (v.EndsWith('天') || v.EndsWith('d') || v.EndsWith('D'))
        {
            if (int.TryParse(v[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days is > 0 and < 100000)
                return (today.AddDays(-(days - 1)), today.AddDays(1));
            return null;
        }
        var parts = v.Split(['-', '/', '.'], StringSplitOptions.None);
        if (parts.Length is < 1 or > 3 || parts.Any(p => p.Length == 0 || !p.All(char.IsAsciiDigit))) return null;
        try
        {
            var year = int.Parse(parts[0], CultureInfo.InvariantCulture);
            if (year is < 1900 or > 9999) return null;
            if (parts.Length == 1) return (new DateTime(year, 1, 1), new DateTime(year + 1, 1, 1));
            var month = int.Parse(parts[1], CultureInfo.InvariantCulture);
            if (parts.Length == 2) return (new DateTime(year, month, 1), new DateTime(year, month, 1).AddMonths(1));
            var day = new DateTime(year, month, int.Parse(parts[2], CultureInfo.InvariantCulture));
            return (day, day.AddDays(1));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
