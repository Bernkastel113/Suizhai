using System.Text;
using System.Text.RegularExpressions;

namespace Suizhai.Core;

/// <summary>
/// "整理文本"：把从 PDF、扫描件、截图识字得到的文字整理成正常段落。
/// <list type="bullet">
/// <item>合并排版造成的断行（句子中间换行），保留段落、标题和列表的换行；英文行尾连字符断词接回去。</item>
/// <item>去掉汉字之间、中文标点两边多余的空格，连续空格合成一个。</item>
/// <item>汉字旁边的半角标点改成全角，全角字母数字改成半角。</item>
/// </list>
/// 空行原样保留（连续多个空行合成一个）。
/// </summary>
public static partial class TextTidy
{
    public static string Tidy(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        text = ToHalfWidthAlnum(TextUtil.NormalizeNewlines(text)).Replace("​", "");

        // 按空行分块，块内判断哪些换行是排版断行
        var blocks = new List<List<string>>();
        var current = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                if (current.Count > 0) blocks.Add(current);
                current = [];
                continue;
            }
            current.Add(raw.TrimEnd());
        }
        if (current.Count > 0) blocks.Add(current);

        var result = string.Join("\n\n", blocks.Select(JoinBlock));
        return ConvertPunctuation(result);
    }

    // ---------- 断行 ----------

    static string JoinBlock(List<string> rawLines)
    {
        // 行首缩进（两个以上空格或全角空格）表示新段落，先记下来再去掉
        var indented = rawLines.Select(l => IndentRegex().IsMatch(l)).ToList();
        var lines = rawLines.Select(l => CleanSpaces(l.Trim(' ', '\t', '　'))).ToList();
        if (lines.Count == 1) return lines[0];

        var widths = lines.Select(DisplayWidth).ToList();
        var maxWidth = widths.Max();
        // 看起来是"排满一行再折行"的版式：行不太长（书页、PDF 一行最多五六十个汉字），
        // 并且至少一半的行（不算最后一行）接近最长行。网页上整段一行的文字不算。
        var body = widths.Take(widths.Count - 1).ToList();
        var full = body.Count(w => w >= maxWidth * 0.85);
        var wrapped = maxWidth <= 130 && full * 2 >= body.Count && full >= Math.Min(2, body.Count);

        var sb = new StringBuilder(lines[0]);
        for (var i = 1; i < lines.Count; i++)
        {
            var prev = lines[i - 1];
            var next = lines[i];
            if (KeepBreak(prev, widths[i - 1], next, indented[i], maxWidth, wrapped))
            {
                sb.Append('\n').Append(next);
                continue;
            }
            // 英文断词：word-\nword → wordword（仅限 ASCII 英文字母，避免误伤"中文-\nword"）
            if (prev.Length >= 2 && prev[^1] == '-' && char.IsAsciiLetter(prev[^2]) && next.Length > 0 && char.IsAsciiLetterLower(next[0]))
            {
                sb.Length--;
                sb.Append(next);
                continue;
            }
            if (NeedsSpaceBetween(prev[^1], next[0])) sb.Append(' ');
            sb.Append(next);
        }
        return sb.ToString();
    }

    static bool KeepBreak(string prev, int prevWidth, string next, bool nextIndented, int maxWidth, bool wrapped)
    {
        if (prev.Length == 0 || next.Length == 0) return true;
        if (nextIndented || ListItemRegex().IsMatch(next)) return true;

        var last = prev[^1];
        if (IsSentenceEnd(last))
        {
            // 句末：排满一行的版式里，这一行也排满了，说明句子刚好在行尾结束，段落还没完
            return !(wrapped && prevWidth >= maxWidth * 0.9);
        }
        if (IsContinuing(last)) return false;
        // 没有标点又明显短的一行：标题、署名之类，单独成行
        return prevWidth < maxWidth * 0.6;
    }

    static bool IsSentenceEnd(char c) => c is '。' or '！' or '？' or '!' or '?' or '.' or '…' or '：' or ':' or '；' or ';'
        or '”' or '’' or '」' or '』' or '）' or ')' or '】' or '"';

    /// <summary>行尾是这些符号时句子一定没完。</summary>
    static bool IsContinuing(char c) => c is '，' or ',' or '、' or '—' or '-' or '（' or '(' or '“' or '‘' or '「' or '『' or '《';

    static bool NeedsSpaceBetween(char left, char right) => !IsCjkLike(left) && !IsCjkLike(right);

    /// <summary>显示宽度：汉字、全角符号算 2，其他算 1。</summary>
    static int DisplayWidth(string s) => s.Sum(c => IsCjkLike(c) ? 2 : 1);

    // ---------- 空格 ----------

    /// <summary>连续空白合成一个空格；汉字之间、中文标点两边的空格去掉。</summary>
    static string CleanSpaces(string line)
    {
        line = SpaceRunRegex().Replace(line, " ");
        if (!line.Contains(' ')) return line;
        var sb = new StringBuilder(line.Length);
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == ' ' && i > 0 && i < line.Length - 1)
            {
                var (l, r) = (line[i - 1], line[i + 1]);
                if (IsCjkPunct(l) || IsCjkPunct(r) || IsCjkLike(l) && IsCjkLike(r)) continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    // ---------- 标点 ----------

    static string ConvertPunctuation(string text)
    {
        // 保护 Markdown 链接与裸 URL，避免把其中的括号或标点改成全角破坏链接
        var protectedTokens = new List<string>();
        text = ProtectedLinkOrUrlRegex().Replace(text, m =>
        {
            var token = $"\uE000{protectedTokens.Count}\uE001";
            protectedTokens.Add(m.Value);
            return token;
        });

        // 汉字后面的 "..." → "……"
        text = EllipsisRegex().Replace(text, "$1……");
        // 括号里有汉字：整对改成全角
        text = ParenRegex().Replace(text, m => HasHan(m.Groups[1].Value) ? $"（{m.Groups[1].Value.Trim()}）" : m.Value);

        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (c is not (',' or ';' or ':' or '?' or '!' or '.')) continue;
            var prev = i > 0 ? chars[i - 1] : '\0';
            var next = i + 1 < chars.Length ? chars[i + 1] : '\0';
            var prevSolid = PrevSolid(chars, i);
            var nextSolid = next == ' ' && i + 2 < chars.Length ? chars[i + 2] : next;
            if (char.IsAsciiDigit(prev) && char.IsAsciiDigit(next)) continue;   // 1,000  3.14  12:30
            if (c == ':' && next == '/') continue;                                // 网址 https://

            var convert = c == '.'
                // 句号只在汉字后面、并且后面不是字母数字（避免 "文件.txt"）时转换
                ? IsHan(prev) && !char.IsAsciiLetterOrDigit(next)
                : IsHan(prevSolid) || prevSolid is '”' or '’' or '」' or '』' or '）' or '》' or '】'
                  || IsHan(nextSolid) && !char.IsAsciiDigit(prevSolid) && prevSolid is not ('\0' or '\n');
            if (!convert) continue;
            chars[i] = c switch { ',' => '，', ';' => '；', ':' => '：', '?' => '？', '!' => '！', _ => '。' };
        }
        // 改成全角后，标点两边原来的空格就多余了
        var cleaned = string.Join("\n", new string(chars).Split('\n').Select(CleanSpaces));
        if (protectedTokens.Count == 0) return cleaned;
        return ProtectedTokenRegex().Replace(cleaned, m => protectedTokens[int.Parse(m.Groups[1].Value)]);
    }

    static char PrevSolid(char[] chars, int i)
    {
        var j = i - 1;
        if (j >= 0 && chars[j] == ' ') j--;
        return j >= 0 ? chars[j] : '\0';
    }

    /// <summary>全角字母、数字（ＡＢＣ１２３）改成半角。</summary>
    static string ToHalfWidthAlnum(string text)
    {
        if (!text.Any(c => c is >= '０' and <= '９' or >= 'Ａ' and <= 'Ｚ' or >= 'ａ' and <= 'ｚ')) return text;
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (chars[i] is >= '０' and <= '９' or >= 'Ａ' and <= 'Ｚ' or >= 'ａ' and <= 'ｚ')
                chars[i] = (char)(chars[i] - 0xFEE0);
        return new string(chars);
    }

    // ---------- 字符分类 ----------

    static bool IsHan(char c) => c is >= '一' and <= '鿿' or >= '㐀' and <= '䶿' or >= '豈' and <= '﫿';

    static bool HasHan(string s) => s.Any(IsHan);

    /// <summary>中文标点（含全角符号、中文引号、省略号、破折号）。</summary>
    static bool IsCjkPunct(char c) => c is >= '　' and <= '〿' or >= '！' and <= '／' or >= '：' and <= '＠'
        or >= '［' and <= '｀' or >= '｛' and <= '･' or '“' or '”' or '‘' or '’' or '…' or '—' or '·';

    /// <summary>汉字、假名、韩文、全角字符和中文标点：这些字符之间不需要空格。</summary>
    static bool IsCjkLike(char c) => IsHan(c) || IsCjkPunct(c) || c is >= '⺀' and <= '鿿' or >= '가' and <= '힯'
        or >= '＀' and <= '￯';

    [GeneratedRegex(@"^( {2,}|\t|　)")]
    private static partial Regex IndentRegex();

    /// <summary>列表、编号、章节开头：- • · ● 1. 1、 (1) （一） 一、 第三章。</summary>
    [GeneratedRegex(@"^([-*•·●▪◦]\s|\d{1,3}[.、．)]\s?|[(（][\d一二三四五六七八九十]{1,3}[)）]|[一二三四五六七八九十]{1,3}、|第[\d一二三四五六七八九十百]+[章节条部篇])")]
    private static partial Regex ListItemRegex();

    [GeneratedRegex(@"[ \t　]+")]
    private static partial Regex SpaceRunRegex();

    [GeneratedRegex(@"([一-鿿])(\.\.\.|。。。|\.{6})")]
    private static partial Regex EllipsisRegex();

    [GeneratedRegex(@"\(([^()\n]*)\)")]
    private static partial Regex ParenRegex();

    [GeneratedRegex(@"\[[^\]\n]+\]\(https?://[^\s)\n]+\)|https?://[^\s<>""'`\n]+", RegexOptions.IgnoreCase)]
    private static partial Regex ProtectedLinkOrUrlRegex();

    [GeneratedRegex(@"\uE000(\d+)\uE001")]
    private static partial Regex ProtectedTokenRegex();
}
