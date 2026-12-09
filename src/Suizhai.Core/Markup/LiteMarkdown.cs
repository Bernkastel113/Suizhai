using System.Text;

namespace Suizhai.Core.Markup;

public enum MdBlockKind { Paragraph, Quote, Bullet, Ordered, Heading, CodeBlock }

/// <summary>
/// 一个块：段落、引用（一行或连续几行）、一个列表项、标题或围栏代码块。Lines 是块里的每一行（行内已经解析好）。
/// Number：有序列表的序号；标题的级别（1–3）。Language：代码块的语言标记（可为空）。
/// FirstLine / LastLine：在原文里占的行（从 0 数），程序生成的块是 -1。
/// </summary>
public sealed record MdBlock(MdBlockKind Kind, IReadOnlyList<IReadOnlyList<MdInline>> Lines, int Number = 0)
{
    public int FirstLine { get; init; } = -1;
    public int LastLine { get; init; } = -1;
    public string Language { get; init; } = "";
}

public enum MdInlineKind { Text, Bold, Highlight, Code, Link, Ref, Italic, Strike }

/// <summary>
/// 行内元素。Bold、Italic、Strike、Highlight 的内容在 Children 里（可以互相嵌套）；Link 的文字在 Children、网址在 Target；
/// Ref 是对另一条摘录的引用 <c>[[…]]</c>，Text 是括号里的原文。
/// </summary>
public sealed record MdInline(MdInlineKind Kind, string Text = "", string? Target = null, IReadOnlyList<MdInline>? Children = null);

/// <summary>
/// 摘录正文支持的一小部分 Markdown：<c>**加粗**</c>、<c>*斜体*</c>、<c>~~删除线~~</c>、<c>==划重点==</c>、<c>`行内代码`</c>、
/// <c>[文字](网址)</c>、网址自动变成链接、<c>[[摘录引用]]</c>，以及 <c># 标题</c>（三级）、<c>&gt; 引用</c>、<c>- 列表</c> / <c>1. 列表</c>。
/// 存储仍是纯文本，这里只负责解析（排版用）和去掉标记（列表预览用）；写回见 <see cref="MarkdownWriter"/>。
/// 和完整的 Markdown 不同：单个换行就是换行（摘录常常按行排版），标记不能跨行，没闭合的标记按原样显示。
/// 2.1 起加了标题、斜体、删除线；<see cref="ParseLegacy"/> 按 2.0 的规则解析，用来找出显示会变的旧摘录。
/// </summary>
public static class LiteMarkdown
{
    // ---------- 块 ----------

    public static IReadOnlyList<MdBlock> Parse(string? text) => Parse(text, legacy: false);

    /// <summary>按 2.0 的规则解析（没有标题、斜体、删除线和新增的转义）。</summary>
    public static IReadOnlyList<MdBlock> ParseLegacy(string? text) => Parse(text, legacy: true);

    static IReadOnlyList<MdBlock> Parse(string? text, bool legacy)
    {
        var blocks = new List<MdBlock>();
        if (string.IsNullOrEmpty(text)) return blocks;
        var lines = TextUtil.NormalizeNewlines(text).Split('\n');
        var paragraph = new List<IReadOnlyList<MdInline>>();
        var quote = new List<IReadOnlyList<MdInline>>();
        var groupStart = -1;

        void Flush(int lastLine)
        {
            if (paragraph.Count > 0) blocks.Add(new MdBlock(MdBlockKind.Paragraph, paragraph.ToList()) { FirstLine = groupStart, LastLine = lastLine });
            if (quote.Count > 0) blocks.Add(new MdBlock(MdBlockKind.Quote, quote.ToList()) { FirstLine = groupStart, LastLine = lastLine });
            paragraph.Clear();
            quote.Clear();
            groupStart = -1;
        }

        for (var n = 0; n < lines.Length; n++)
        {
            var rawLine = lines[n];
            var line = rawLine.TrimEnd();
            if (line.Trim().Length == 0)
            {
                Flush(n - 1);
                continue;
            }
            if (!legacy && TryFenceStart(line) is { } fence)
            {
                var close = FindFenceClose(lines, n + 1, fence.Ticks);
                if (close >= 0)
                {
                    Flush(n - 1);
                    var codeLines = new List<IReadOnlyList<MdInline>>();
                    for (var k = n + 1; k < close; k++)
                    {
                        var code = lines[k].TrimEnd('\r');
                        codeLines.Add(code.Length > 0 ? [new MdInline(MdInlineKind.Text, code)] : []);
                    }
                    if (codeLines.Count == 0) codeLines.Add([]);
                    blocks.Add(new MdBlock(MdBlockKind.CodeBlock, codeLines)
                    {
                        FirstLine = n, LastLine = close, Language = fence.Language,
                    });
                    n = close;
                    continue;
                }
            }
            // 行首的 \- \> \1 \` 等：不是列表、引用、代码块，去掉这个反斜杠后当普通文字
            if (!legacy && LineEscape(line) is { } escaped)
            {
                if (quote.Count > 0) Flush(n - 1);
                if (groupStart < 0) groupStart = n;
                paragraph.Add(ParseInline(escaped, legacy));
                continue;
            }
            if (!legacy && Heading(line) is { } heading)
            {
                Flush(n - 1);
                blocks.Add(new MdBlock(MdBlockKind.Heading, [ParseInline(heading.Content, legacy)], heading.Level) { FirstLine = n, LastLine = n });
                continue;
            }
            if (QuoteContent(line) is { } quoted)
            {
                if (paragraph.Count > 0) Flush(n - 1);
                if (groupStart < 0) groupStart = n;
                quote.Add(ParseInline(quoted, legacy));
                continue;
            }
            if (ListItem(line) is { } item)
            {
                Flush(n - 1);
                blocks.Add(new MdBlock(item.Kind, [ParseInline(item.Content, legacy)], item.Number) { FirstLine = n, LastLine = n });
                continue;
            }
            if (quote.Count > 0) Flush(n - 1);
            if (groupStart < 0) groupStart = n;
            paragraph.Add(ParseInline(line, legacy));
        }
        Flush(lines.Length - 1);
        return blocks;
    }

    /// <summary>围栏代码块起始行：行首（缩进后）3 个以上反引号，可选语言名（不含反引号与空白）。</summary>
    static (int Ticks, string Language)? TryFenceStart(string line)
    {
        var t = line.TrimStart();
        var ticks = 0;
        while (ticks < t.Length && t[ticks] == '`') ticks++;
        if (ticks < 3) return null;
        var rest = t[ticks..].Trim();
        if (rest.Contains('`')) return null;
        return (ticks, rest);
    }

    static int FindFenceClose(string[] lines, int from, int minTicks)
    {
        for (var i = from; i < lines.Length; i++)
        {
            var t = lines[i].Trim();
            if (t.Length >= minTicks && t.All(c => c == '`')) return i;
        }
        return -1;
    }

    /// <summary>行首（缩进之后）的反斜杠加上 - + &gt; • · ` 或数字：返回去掉反斜杠的这一行；否则 null。# 和 * 由行内转义处理。</summary>
    static string? LineEscape(string line)
    {
        var lead = line.Length - line.TrimStart().Length;
        if (lead + 1 >= line.Length || line[lead] != '\\') return null;
        var c = line[lead + 1];
        return c is '-' or '+' or '>' or '＞' or '•' or '·' or '`' || char.IsAsciiDigit(c) ? line.Remove(lead, 1) : null;
    }

    /// <summary>"# 标题"、"## 标题"、"### 标题"：井号后面必须有空格和文字。四个以上的井号不算。</summary>
    static (int Level, string Content)? Heading(string line)
    {
        var t = line.TrimStart();
        var level = 0;
        while (level < t.Length && t[level] == '#') level++;
        if (level is < 1 or > 3 || level >= t.Length || t[level] != ' ') return null;
        var content = t[(level + 1)..].Trim();
        return content.Length == 0 ? null : (level, content);
    }

    /// <summary>"&gt; 内容" 或 "&gt;内容"（中文的"＞"也算），返回内容；不是引用返回 null。</summary>
    static string? QuoteContent(string line)
    {
        var t = line.TrimStart();
        if (t.Length == 0 || t[0] is not ('>' or '＞')) return null;
        return t.Length > 1 && t[1] == ' ' ? t[2..] : t[1..];
    }

    /// <summary>"- 内容"、"* 内容"、"+ 内容"、"• 内容"，或 "3. 内容"、"3) 内容"。</summary>
    static (MdBlockKind Kind, string Content, int Number)? ListItem(string line)
    {
        var t = line.TrimStart();
        if (t.Length >= 2 && t[0] is '-' or '*' or '+' or '•' or '·' && t[1] == ' ' && t[2..].Trim().Length > 0)
        {
            // "**加粗** 开头"不是列表：星号后面必须是空格
            return (MdBlockKind.Bullet, t[2..].TrimStart(), 0);
        }
        var digits = 0;
        while (digits < t.Length && digits < 4 && char.IsAsciiDigit(t[digits])) digits++;
        if (digits > 0 && digits + 1 < t.Length && t[digits] is '.' or ')' && t[digits + 1] == ' ' && t[(digits + 2)..].Trim().Length > 0)
            return (MdBlockKind.Ordered, t[(digits + 2)..].TrimStart(), int.Parse(t[..digits]));
        return null;
    }

    // ---------- 行内 ----------

    public static IReadOnlyList<MdInline> ParseInline(string text) => ParseInline(text, legacy: false);

    static IReadOnlyList<MdInline> ParseInline(string text, bool legacy)
    {
        var result = new List<MdInline>();
        ParseInline(text, 0, text.Length, result, legacy);
        return result;
    }

    /// <summary>反斜杠可以转义的字符（2.0 只有前六个）。</summary>
    internal static bool IsEscapable(char c, bool legacy) => c is '*' or '=' or '`' or '[' or ']' or '\\' || !legacy && c is '~' or '#';

    static void ParseInline(string s, int start, int end, List<MdInline> output, bool legacy)
    {
        var buffer = new StringBuilder();
        void FlushText()
        {
            if (buffer.Length == 0) return;
            output.Add(new MdInline(MdInlineKind.Text, buffer.ToString()));
            buffer.Clear();
        }

        void Wrap(MdInlineKind kind, int from, int to)
        {
            FlushText();
            var children = new List<MdInline>();
            ParseInline(s, from, to, children, legacy);
            output.Add(new MdInline(kind, Children: children));
        }

        var i = start;
        while (i < end)
        {
            var c = s[i];
            // 反斜杠转义标记字符
            if (c == '\\' && i + 1 < end && IsEscapable(s[i + 1], legacy))
            {
                buffer.Append(s[i + 1]);
                i += 2;
                continue;
            }
            if (c == '`')
            {
                var close = s.IndexOf('`', i + 1, end - i - 1);
                if (close > i + 1)
                {
                    FlushText();
                    output.Add(new MdInline(MdInlineKind.Code, s[(i + 1)..close]));
                    i = close + 1;
                    continue;
                }
            }
            if (Pair(s, i, end, "**") is { } bold)
            {
                Wrap(MdInlineKind.Bold, i + 2, bold);
                i = bold + 2;
                continue;
            }
            if (!legacy && Italic(s, i, start, end) is { } italic)
            {
                Wrap(MdInlineKind.Italic, i + 1, italic);
                i = italic + 1;
                continue;
            }
            if (!legacy && Pair(s, i, end, "~~") is { } strike)
            {
                Wrap(MdInlineKind.Strike, i + 2, strike);
                i = strike + 2;
                continue;
            }
            if (Pair(s, i, end, "==") is { } mark)
            {
                Wrap(MdInlineKind.Highlight, i + 2, mark);
                i = mark + 2;
                continue;
            }
            if (c == '[' && i + 1 < end && s[i + 1] == '[')
            {
                var close = s.IndexOf("]]", i + 2, end - i - 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    FlushText();
                    output.Add(new MdInline(MdInlineKind.Ref, s[(i + 2)..close].Trim()));
                    i = close + 2;
                    continue;
                }
            }
            if (c == '[' && Link(s, i, end) is { } link)
            {
                FlushText();
                var children = new List<MdInline>();
                ParseInline(s, i + 1, link.LabelEnd, children, legacy);
                output.Add(new MdInline(MdInlineKind.Link, Target: link.Url, Children: children));
                i = link.Next;
                continue;
            }
            if (c is 'h' or 'H' && AutoLinkLength(s, i, end) is var n and > 0 && (i == start || !char.IsAsciiLetterOrDigit(s[i - 1])))
            {
                FlushText();
                var url = s.Substring(i, n);
                output.Add(new MdInline(MdInlineKind.Link, Target: url, Children: [new MdInline(MdInlineKind.Text, url)]));
                i += n;
                continue;
            }
            buffer.Append(c);
            i++;
        }
        FlushText();
    }

    static bool IsEscaped(string s, int index, int bound)
    {
        var count = 0;
        for (var k = index - 1; k >= bound && s[k] == '\\'; k--) count++;
        return (count & 1) == 1;
    }

    /// <summary>在 i 处开始的 marker 的闭合位置（中间至少有一个非空白字符）；跳过反引号行内代码；没有返回 null。</summary>
    static int? Pair(string s, int i, int end, string marker)
    {
        if (i + marker.Length > end || string.CompareOrdinal(s, i, marker, 0, marker.Length) != 0) return null;
        var from = i + marker.Length;
        // "== " 后面紧跟空白的不算（避免把 a == b 当成划重点）
        if (from >= end || char.IsWhiteSpace(s[from])) return null;
        for (var j = from; j + marker.Length <= end; j++)
        {
            if (s[j] == '`' && !IsEscaped(s, j, from))
            {
                var closeCode = s.IndexOf('`', j + 1, end - j - 1);
                if (closeCode > j + 1)
                {
                    j = closeCode;
                    continue;
                }
            }
            if (j == from) continue;
            if (IsEscaped(s, j, from)) continue;
            if (string.CompareOrdinal(s, j, marker, 0, marker.Length) == 0 && !char.IsWhiteSpace(s[j - 1]))
            {
                // "***" 这样连着的，取最后一个
                while (j + marker.Length < end && s[j + marker.Length] == marker[0] && marker[0] == '*') j++;
                return j;
            }
        }
        return null;
    }

    /// <summary>
    /// *斜体*：单个星号（不是 ** 的一部分），后面紧跟文字；同一行里有紧挨着文字的另一个单个星号收尾。
    /// 两边挨着数字的不算（"3*4*5" 是算式）。返回收尾星号的位置；不是斜体返回 null。
    /// </summary>
    static int? Italic(string s, int i, int start, int end)
    {
        if (s[i] != '*' || i + 1 >= end || char.IsWhiteSpace(s[i + 1]) || s[i + 1] == '*') return null;
        if (i > start && (s[i - 1] == '*' || char.IsAsciiDigit(s[i - 1]))) return null;
        for (var j = i + 1; j < end; j++)
        {
            if (s[j] == '`' && !IsEscaped(s, j, i + 1))
            {
                var closeCode = s.IndexOf('`', j + 1, end - j - 1);
                if (closeCode > j + 1)
                {
                    j = closeCode;
                    continue;
                }
            }
            if (j == i + 1) continue;
            if (s[j] != '*') continue;
            if (IsEscaped(s, j, i + 1)) continue;
            // 遇到 **：是加粗的标记，跳过整组星号；三个连着的（"…**加粗***"）最后一个收尾斜体
            if (j + 1 < end && s[j + 1] == '*')
            {
                var runStart = j;
                while (j + 1 < end && s[j + 1] == '*') j++;
                if ((j - runStart + 1) % 2 == 1 && !char.IsWhiteSpace(s[runStart - 1]) && (j + 1 >= end || !char.IsAsciiDigit(s[j + 1]))) return j;
                continue;
            }
            if (char.IsWhiteSpace(s[j - 1])) continue;
            if (j + 1 < end && char.IsAsciiDigit(s[j + 1])) continue;
            return j;
        }
        return null;
    }

    /// <summary>[文字](http://…)：只认 http、https 和 mailto 链接；标签不跨越未转义方括号，网址支持成对括号。</summary>
    static (int LabelEnd, string Url, int Next)? Link(string s, int i, int end)
    {
        var close = -1;
        for (var j = i + 1; j < end; j++)
        {
            if (s[j] == '\\' && j + 1 < end) { j++; continue; }
            if (s[j] == '[') return null;
            if (s[j] == ']')
            {
                close = j;
                break;
            }
        }
        if (close <= i + 1 || close + 1 >= end || s[close + 1] != '(') return null;
        var depth = 0;
        var urlEnd = -1;
        for (var j = close + 2; j < end; j++)
        {
            var c = s[j];
            if (c == '(') depth++;
            else if (c == ')')
            {
                if (depth == 0) { urlEnd = j; break; }
                depth--;
            }
        }
        if (urlEnd < 0) return null;
        var url = s[(close + 2)..urlEnd].Trim();
        if (!IsSafeUrl(url)) return null;
        return (close, url, urlEnd + 1);
    }

    public static bool IsSafeUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";

    /// <summary>从 i 开始的 http(s):// 网址长度，遇到空白、中文标点或成对括号外的右括号结束；末尾的英文标点不算。</summary>
    internal static int AutoLinkLength(string s, int i, int end)
    {
        var rest = end - i;
        var prefix = rest >= 8 && string.Compare(s, i, "https://", 0, 8, StringComparison.OrdinalIgnoreCase) == 0 ? 8
            : rest >= 7 && string.Compare(s, i, "http://", 0, 7, StringComparison.OrdinalIgnoreCase) == 0 ? 7 : 0;
        if (prefix == 0) return 0;
        var j = i + prefix;
        var depth = 0;
        while (j < end)
        {
            var c = s[j];
            if (char.IsWhiteSpace(c) || c > 0x2E7F || c is '<' or '>' or '"' or '`') break;
            if (c == '(') depth++;
            else if (c == ')')
            {
                if (depth == 0) break;
                depth--;
            }
            j++;
        }
        while (j > i + prefix && s[j - 1] is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or '*' or '=' or '~') j--;
        return j - i > prefix ? j - i : 0;
    }

    // ---------- 纯文本 ----------

    /// <summary>去掉标记，只留文字（列表预览、回顾卡片用）。列表项保留"· "或序号，引用去掉"&gt;"，标题去掉"#"。</summary>
    public static string ToPlainText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        // 没有任何标记字符时原样返回，省得每条列表项都解析一遍
        if (text.AsSpan().IndexOfAny("*=`[>＞-+•·\\~#") < 0) return text;
        var sb = new StringBuilder(text.Length);
        var previousIsList = false;
        foreach (var block in Parse(text))
        {
            var isList = block.Kind is MdBlockKind.Bullet or MdBlockKind.Ordered;
            // 连着的列表项之间只换一行
            if (sb.Length > 0) sb.Append(isList && previousIsList ? "\n" : "\n\n");
            previousIsList = isList;
            for (var l = 0; l < block.Lines.Count; l++)
            {
                if (l > 0) sb.Append('\n');
                if (block.Kind == MdBlockKind.Bullet) sb.Append("· ");
                else if (block.Kind == MdBlockKind.Ordered) sb.Append(block.Number).Append(". ");
                AppendPlain(sb, block.Lines[l]);
            }
        }
        return sb.ToString();
    }

    public static string PlainOf(IReadOnlyList<MdInline> inlines)
    {
        var sb = new StringBuilder();
        AppendPlain(sb, inlines);
        return sb.ToString();
    }

    static void AppendPlain(StringBuilder sb, IReadOnlyList<MdInline> inlines)
    {
        foreach (var inline in inlines)
        {
            if (inline.Children is { } children) AppendPlain(sb, children);
            else sb.Append(inline.Text);
        }
    }

    // ---------- 结构比较 ----------

    /// <summary>
    /// 一组块的结构摘要：只看排出来的样子（块的种类、每一行的格式和文字），不看原文怎么写。
    /// 相邻的同类格式合并、连续的有序列表按第一项往下编号（和排版时一样）。两段原文摘要相同，显示就相同。
    /// </summary>
    public static string Describe(IReadOnlyList<MdBlock> blocks)
    {
        var sb = new StringBuilder();
        var previous = (MdBlockKind?)null;
        var number = 0;
        foreach (var block in blocks)
        {
            number = block.Kind == MdBlockKind.Ordered ? previous == MdBlockKind.Ordered ? number + 1 : block.Number : 0;
            DescribeBlock(sb, block, number);
            previous = block.Kind;
        }
        return sb.ToString();
    }

    /// <summary>单个块的摘要。number：有序列表这一项实际显示的序号。</summary>
    internal static void DescribeBlock(StringBuilder sb, MdBlock block, int number)
    {
        sb.Append(block.Kind switch
        {
            MdBlockKind.Quote => "Q",
            MdBlockKind.Bullet => "U",
            MdBlockKind.Ordered => "O" + number,
            MdBlockKind.Heading => "H" + block.Number,
            MdBlockKind.CodeBlock => block.Language.Length > 0 ? "C:" + block.Language : "C",
            _ => "P",
        });
        foreach (var line in block.Lines)
        {
            sb.Append('|');
            DescribeInlines(sb, Normalize(line));
        }
        sb.Append('\n');
    }

    static void DescribeInlines(StringBuilder sb, IReadOnlyList<MdInline> inlines)
    {
        foreach (var x in inlines)
        {
            switch (x.Kind)
            {
                case MdInlineKind.Text:
                    sb.Append(x.Text.Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}").Replace("|", "\\|"));
                    break;
                case MdInlineKind.Code or MdInlineKind.Ref:
                    sb.Append(x.Kind == MdInlineKind.Code ? "{c:" : "{r:").Append(x.Text.Replace("}", "\\}")).Append('}');
                    break;
                default:
                    sb.Append('{').Append(x.Kind switch
                    {
                        MdInlineKind.Bold => "b",
                        MdInlineKind.Italic => "i",
                        MdInlineKind.Strike => "s",
                        MdInlineKind.Highlight => "m",
                        _ => "a " + x.Target,
                    }).Append(':');
                    DescribeInlines(sb, x.Children ?? []);
                    sb.Append('}');
                    break;
            }
        }
    }

    static bool IsMark(MdInlineKind kind) => kind is MdInlineKind.Bold or MdInlineKind.Italic or MdInlineKind.Strike or MdInlineKind.Highlight;

    /// <summary>
    /// 合并相邻的文字、相邻的同类格式，去掉空的格式；加粗等格式开头结尾的空白挪到外面
    /// （"** 字**" 写不出来，排版上也看不出区别）。
    /// </summary>
    public static IReadOnlyList<MdInline> Normalize(IReadOnlyList<MdInline> inlines)
    {
        var result = new List<MdInline>();

        void Add(MdInline x)
        {
            if (x.Kind == MdInlineKind.Text && x.Text.Length == 0) return;
            if (IsMark(x.Kind) && x.Children is not { Count: > 0 }) return;
            if (result.Count > 0 && result[^1] is var last)
            {
                if (last.Kind == MdInlineKind.Text && x.Kind == MdInlineKind.Text)
                {
                    result[^1] = last with { Text = last.Text + x.Text };
                    return;
                }
                if (last.Kind == x.Kind && IsMark(x.Kind) || last.Kind == MdInlineKind.Link && x.Kind == MdInlineKind.Link && last.Target == x.Target)
                {
                    result[^1] = last with { Children = Normalize([.. last.Children!, .. x.Children!]) };
                    return;
                }
            }
            result.Add(x);
        }

        foreach (var raw in inlines)
        {
            var x = raw.Children is { } children ? raw with { Children = Normalize(children) } : raw;
            if (!IsMark(x.Kind) || x.Children is not { Count: > 0 } kids)
            {
                Add(x);
                continue;
            }
            var list = kids.ToList();
            var lead = "";
            var trail = "";
            if (list[0] is { Kind: MdInlineKind.Text } first)
            {
                var trimmed = first.Text.TrimStart();
                lead = first.Text[..(first.Text.Length - trimmed.Length)];
                list[0] = first with { Text = trimmed };
            }
            if (list[^1] is { Kind: MdInlineKind.Text } final)
            {
                var trimmed = final.Text.TrimEnd();
                trail = final.Text[trimmed.Length..];
                list[^1] = final with { Text = trimmed };
            }
            Add(new MdInline(MdInlineKind.Text, lead));
            Add(x with { Children = list.Where(k => k.Kind != MdInlineKind.Text || k.Text.Length > 0).ToList() });
            Add(new MdInline(MdInlineKind.Text, trail));
        }
        return result;
    }

    // ---------- 2.0 → 2.1 的兼容 ----------

    /// <summary>这段正文按新规则（标题、斜体、删除线、新的转义）显示会和 2.0 不一样。</summary>
    public static bool ChangedByNewRules(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.AsSpan().IndexOfAny("*~#\\") < 0) return false;
        return Describe(Parse(text)) != Describe(ParseLegacy(text));
    }

    /// <summary>
    /// 给旧正文加上转义，让它在新规则下显示得和 2.0 一样：行首像标题的 # 前、单个星号前、~~ 前、
    /// 原来不算转义的 \~ \# 的反斜杠前加反斜杠。加完再核对一遍，还是不一样就返回 null（这条保持不动）。
    /// </summary>
    public static string? EscapeForNewRules(string text)
    {
        var target = Describe(ParseLegacy(text));
        var lines = TextUtil.NormalizeNewlines(text).Split('\n');
        for (var n = 0; n < lines.Length; n++) lines[n] = EscapeLine(lines[n]);
        var result = string.Join("\n", lines);
        return Describe(Parse(result)) == target ? result : null;
    }

    static string EscapeLine(string line)
    {
        var sb = new StringBuilder(line.Length + 4);
        var lead = line.Length - line.TrimStart().Length;
        sb.Append(line, 0, lead);
        var t = line[lead..];
        if (Heading(t) is not null) sb.Append('\\');
        // 2.0 里列表的 "* " 开头保持原样
        var from = 0;
        if (t.StartsWith("* ", StringComparison.Ordinal))
        {
            sb.Append("* ");
            from = 2;
        }
        var inCode = false;
        for (var i = from; i < t.Length; i++)
        {
            var c = t[i];
            if (c == '`' && (inCode || t.IndexOf('`', i + 1) > i + 1)) inCode = !inCode;
            if (inCode)
            {
                sb.Append(c);
                continue;
            }
            if (c == '\\' && i + 1 < t.Length)
            {
                // 2.0 认的转义原样保留；\~ \# 在 2.0 里反斜杠是要显示出来的
                if (IsEscapable(t[i + 1], legacy: true))
                {
                    sb.Append(c).Append(t[i + 1]);
                    i++;
                }
                else if (t[i + 1] is '~' or '#') sb.Append("\\\\");
                else sb.Append(c);
                continue;
            }
            if (c == '*')
            {
                // 连着的几个星号（加粗）原样保留，单个的转义
                var run = 1;
                while (i + run < t.Length && t[i + run] == '*') run++;
                if (run == 1) sb.Append('\\');
                sb.Append('*', run);
                i += run - 1;
                continue;
            }
            if (c == '~' && i + 1 < t.Length && t[i + 1] == '~')
            {
                sb.Append("\\~");
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    // ---------- 编辑 ----------

    /// <summary>
    /// 源码编辑时的 Ctrl+B（marker 为 "**"）、Ctrl+H（"=="）等：给选中的文字加上标记；已经加过的去掉。
    /// 没有选中文字时插入一对标记，光标放在中间。选中好几行时每一行分别加（标记不能跨行）。
    /// 返回新的文字和新的选择范围。
    /// </summary>
    public static (string Text, int SelectionStart, int SelectionLength) ToggleWrap(string text, int start, int length, string marker)
    {
        start = Math.Clamp(start, 0, text.Length);
        length = Math.Clamp(length, 0, text.Length - start);
        var m = marker.Length;

        if (length == 0)
        {
            // 光标正好在一对空标记中间：去掉这对标记
            if (start >= m && start + m <= text.Length && text.AsSpan(start - m, m).SequenceEqual(marker) && text.AsSpan(start, m).SequenceEqual(marker))
                return (text.Remove(start - m, 2 * m), start - m, 0);
            return (text.Insert(start, marker + marker), start + m, 0);
        }

        var selected = text.Substring(start, length);
        // 选中的文字本身带着标记：去掉
        if (length >= 2 * m + 1 && selected.StartsWith(marker, StringComparison.Ordinal) && selected.EndsWith(marker, StringComparison.Ordinal)
            && !selected.Contains('\n'))
        {
            var inner = selected[m..^m];
            return (text.Remove(start, length).Insert(start, inner), start, inner.Length);
        }
        // 标记在选择范围外面紧挨着：去掉
        if (start >= m && start + length + m <= text.Length && text.AsSpan(start - m, m).SequenceEqual(marker)
            && text.AsSpan(start + length, m).SequenceEqual(marker))
            return (text.Remove(start + length, m).Remove(start - m, m), start - m, length);

        // 加上：每一行（去掉行首行尾空白后）分别包起来
        var normalized = selected.Replace("\r\n", "\n");
        var newline = selected.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = normalized.Split('\n').Select(line =>
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) return line;
            var lead = line[..(line.Length - line.TrimStart().Length)];
            var trail = line[line.TrimEnd().Length..];
            return lead + marker + trimmed + marker + trail;
        });
        var wrapped = string.Join(newline, lines);
        var newText = text.Remove(start, length).Insert(start, wrapped);
        // 单行时选中原来的文字（不含标记），方便接着再按一次去掉
        return selected.Contains('\n') ? (newText, start, wrapped.Length) : (newText, start + m + (selected.Length - selected.TrimStart().Length), selected.Trim().Length);
    }
}
