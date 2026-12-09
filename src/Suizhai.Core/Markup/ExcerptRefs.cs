using System.Text.RegularExpressions;

namespace Suizhai.Core.Markup;

/// <summary>
/// 正文、备注里对另一条摘录的引用：<c>[[#123 开头几个字]]</c>（#后面是摘录编号，空格或 | 后面是显示的文字，可以省略）。
/// 在 <c>[[</c> 后面选一条摘录就会插入这样的引用；阅读视图里点它跳过去，同步到 Obsidian 时换成块引用。
/// </summary>
public static partial class ExcerptRefs
{
    [GeneratedRegex(@"\[\[#(\d{1,12})(?:[ |]([^\]\n]*))?\]\]")]
    private static partial Regex RefPattern();

    /// <summary>[[ ]] 里面的文字（例如 "#123 开头"）解析成编号和显示文字；不是摘录引用返回 false。</summary>
    public static bool TryParse(string inner, out long id, out string label)
    {
        var m = RefPattern().Match($"[[{inner}]]");
        if (m.Success && m.Index == 0 && long.TryParse(m.Groups[1].Value, out id))
        {
            label = m.Groups[2].Value.Trim();
            return true;
        }
        id = 0;
        label = "";
        return false;
    }

    /// <summary>文字里引用到的全部摘录编号（按出现顺序，不重复）。</summary>
    public static IReadOnlyList<long> Find(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("[[#", StringComparison.Ordinal)) return [];
        return RefPattern().Matches(text).Select(m => long.Parse(m.Groups[1].Value)).Distinct().ToList();
    }

    /// <summary>生成一个引用：显示文字取被引用那条的开头（去掉换行和方括号，最多 16 个字）。</summary>
    public static string Format(long id, string preview)
    {
        var label = new string(LiteMarkdown.ToPlainText(preview).Where(c => c is not ('[' or ']' or '|' or '\r' or '\n')).ToArray()).Trim();
        if (label.Length > 16) label = label[..16] + "…";
        return label.Length > 0 ? $"[[#{id} {label}]]" : $"[[#{id}]]";
    }

    /// <summary>把引用换成别的写法（同步到笔记时换成 Obsidian 的链接）。replace 返回 null 时保留原样。</summary>
    public static string Replace(string text, Func<long, string, string?> replace)
    {
        if (!text.Contains("[[#", StringComparison.Ordinal)) return text;
        return RefPattern().Replace(text, m => replace(long.Parse(m.Groups[1].Value), m.Groups[2].Value.Trim()) ?? m.Value);
    }
}
