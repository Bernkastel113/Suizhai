using System.Text;

namespace Suizhai.Core.Markup;

/// <summary>
/// 把块（<see cref="MdBlock"/>，例如富文本编辑器里读出来的内容）写回摘录正文用的 Markdown 子集。
/// 写出来的文字再解析一遍，排出来的样子和这些块完全一样；必要时给文字里的 * ~ # 等加反斜杠。
/// <see cref="Compose"/> 还会对照原文：没改动的块照抄原文（连同块之间原来的空行），打开再保存不会改动一个字。
/// </summary>
public static class MarkdownWriter
{
    /// <summary>按标准写法写出（不对照原文）。</summary>
    public static string Write(IReadOnlyList<MdBlock> blocks) => Compose(blocks, (Baseline?)null);

    /// <summary>
    /// 写出这些块；original 是编辑前的原文，没改动的块和它们之间的空行照抄原文。
    /// 结果解析后和 blocks 的结构一致（不一致时退回标准写法）。
    /// </summary>
    public static string Compose(IReadOnlyList<MdBlock> blocks, string? original) =>
        Compose(blocks, original is null ? null : new Baseline(original));

    /// <summary>
    /// 对照用的原文，解析一次反复用（编辑器每次写回都对照同一份原文，长正文时省下一次完整解析）。
    /// </summary>
    public sealed class Baseline
    {
        public Baseline(string original)
        {
            Original = original;
            Source = TextUtil.NormalizeNewlines(original);
            Blocks = LiteMarkdown.Parse(Source).Select(Linkify).ToList();
            Keys = MarkdownWriter.Keys(Blocks);
        }

        public string Original { get; }
        internal string Source { get; }
        internal List<MdBlock> Blocks { get; }
        internal List<string> Keys { get; }
    }

    public static string Compose(IReadOnlyList<MdBlock> blocks, Baseline? baseline)
    {
        blocks = blocks.Select(Linkify).ToList();
        var keys = Keys(blocks);
        if (baseline is not null)
        {
            if (keys.SequenceEqual(baseline.Keys)) return baseline.Original;
            var composed = ComposeWith(blocks, keys, baseline.Source, baseline.Blocks, baseline.Keys);
            if (LiteMarkdown.Describe(LiteMarkdown.Parse(composed)) == LiteMarkdown.Describe(blocks)) return composed;
        }
        return Canonical(blocks);
    }

    static string Canonical(IReadOnlyList<MdBlock> blocks)
    {
        var sb = new StringBuilder();
        var numbers = DisplayNumbers(blocks);
        for (var k = 0; k < blocks.Count; k++)
        {
            if (k > 0) sb.Append(Separator(blocks[k - 1], blocks[k]));
            sb.Append(WriteBlock(blocks[k], numbers[k]));
        }
        return sb.ToString();
    }

    /// <summary>块之间：连着的列表项换一行，其余空一行。</summary>
    static string Separator(MdBlock previous, MdBlock next) =>
        IsList(previous) && IsList(next) ? "\n" : "\n\n";

    static bool IsList(MdBlock b) => b.Kind is MdBlockKind.Bullet or MdBlockKind.Ordered;

    /// <summary>每个块排出来的序号（有序列表按第一项往下数），其余为 0。</summary>
    static int[] DisplayNumbers(IReadOnlyList<MdBlock> blocks)
    {
        var numbers = new int[blocks.Count];
        for (var k = 0; k < blocks.Count; k++)
            if (blocks[k].Kind == MdBlockKind.Ordered)
                numbers[k] = k > 0 && blocks[k - 1].Kind == MdBlockKind.Ordered ? numbers[k - 1] + 1 : blocks[k].Number;
        return numbers;
    }

    /// <summary>
    /// 每个块的比较用摘要。有序列表另外记下是不是一组的第一项（第一项的序号就是原文写的数字，后面的是往下数的），
    /// 保证照抄的原文放在新位置上显示的序号不变。
    /// </summary>
    static List<string> Keys(IReadOnlyList<MdBlock> blocks)
    {
        var numbers = DisplayNumbers(blocks);
        var keys = new List<string>(blocks.Count);
        var sb = new StringBuilder();
        for (var k = 0; k < blocks.Count; k++)
        {
            sb.Clear();
            if (blocks[k].Kind == MdBlockKind.Ordered)
                sb.Append(k > 0 && blocks[k - 1].Kind == MdBlockKind.Ordered ? "c " : $"f{blocks[k].Number} ");
            LiteMarkdown.DescribeBlock(sb, blocks[k], numbers[k]);
            keys.Add(sb.ToString());
        }
        return keys;
    }

    /// <summary>对照原文写：按顺序给每个新块在原文里找摘要相同的块（往后找一段），找到就照抄。</summary>
    static string ComposeWith(IReadOnlyList<MdBlock> blocks, List<string> keys, string source, IReadOnlyList<MdBlock> oldBlocks, List<string> oldKeys)
    {
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++) if (source[i] == '\n') lineStarts.Add(i + 1);
        int LineEnd(int line) => line + 1 < lineStarts.Count ? lineStarts[line + 1] - 1 : source.Length;
        string SourceOf(MdBlock b) => source[lineStarts[b.FirstLine]..LineEnd(b.LastLine)];

        var match = new int[blocks.Count];
        var next = 0;
        for (var k = 0; k < blocks.Count; k++)
        {
            match[k] = -1;
            for (var j = next; j < oldKeys.Count && j < next + 64; j++)
            {
                if (oldKeys[j] != keys[k]) continue;
                match[k] = j;
                next = j + 1;
                break;
            }
        }

        var numbers = DisplayNumbers(blocks);
        var sb = new StringBuilder();
        // 开头原来的空行
        if (blocks.Count > 0 && match[0] == 0 && oldBlocks[0].FirstLine > 0) sb.Append(source, 0, lineStarts[oldBlocks[0].FirstLine]);
        for (var k = 0; k < blocks.Count; k++)
        {
            if (k > 0)
            {
                if (match[k] >= 0 && match[k - 1] >= 0 && match[k] == match[k - 1] + 1)
                {
                    var from = LineEnd(oldBlocks[match[k - 1]].LastLine);
                    sb.Append(source, from, lineStarts[oldBlocks[match[k]].FirstLine] - from);
                }
                else sb.Append(Separator(blocks[k - 1], blocks[k]));
            }
            sb.Append(match[k] >= 0 ? SourceOf(oldBlocks[match[k]]) : WriteBlock(blocks[k], numbers[k]));
        }
        // 结尾原来的空行
        if (blocks.Count > 0 && oldBlocks.Count > 0 && match[^1] == oldBlocks.Count - 1)
            sb.Append(source, LineEnd(oldBlocks[^1].LastLine), source.Length - LineEnd(oldBlocks[^1].LastLine));
        return sb.ToString();
    }

    // ---------- 单个块 ----------

    /// <summary>写一个块：先用尽量少的转义，解析回来不一样就把文字里的标记字符全部转义，还不行就只留文字。</summary>
    static string WriteBlock(MdBlock block, int number)
    {
        var expected = new StringBuilder();
        LiteMarkdown.DescribeBlock(expected, block, number);
        var target = expected.ToString();
        string? last = null;
        foreach (var mode in new[] { Escape.Minimal, Escape.All, Escape.PlainAll })
        {
            last = WriteBlock(block, number, mode);
            if (LiteMarkdown.Describe(LiteMarkdown.Parse(last)) == target) return last;
        }
        return last!;
    }

    enum Escape { Minimal, All, PlainAll }

    static string WriteBlock(MdBlock block, int number, Escape mode)
    {
        string Line(IReadOnlyList<MdInline> line)
        {
            var normalized = LiteMarkdown.Normalize(line);
            return mode == Escape.PlainAll ? EscapeAll(LiteMarkdown.PlainOf(normalized)) : Inlines(normalized, mode == Escape.All);
        }

        string LineStartSafe(string text) => mode == Escape.Minimal ? text : EscapeLineStart(text);

        switch (block.Kind)
        {
            case MdBlockKind.Heading:
                return new string('#', Math.Clamp(block.Number, 1, 3)) + " " + Line(block.Lines[0]);
            case MdBlockKind.Bullet:
                return "- " + Line(block.Lines[0]);
            case MdBlockKind.Ordered:
                return Math.Max(0, number) + ". " + Line(block.Lines[0]);
            case MdBlockKind.Quote:
                return string.Join("\n", block.Lines.Select(l => "> " + Line(l)));
            case MdBlockKind.CodeBlock:
            {
                var rawLines = block.Lines.Select(LiteMarkdown.PlainOf).ToList();
                var maxTicks = 0;
                foreach (var raw in rawLines)
                {
                    var run = 0;
                    foreach (var ch in raw)
                    {
                        if (ch == '`') { run++; if (run > maxTicks) maxTicks = run; }
                        else run = 0;
                    }
                }
                var fence = new string('`', Math.Max(3, maxTicks + 1));
                var lang = block.Language.Contains('`') ? "" : block.Language.Trim();
                return fence + lang + "\n" + string.Join("\n", rawLines) + "\n" + fence;
            }
            default:
                return string.Join("\n", block.Lines.Select(l => LineStartSafe(Line(l))));
        }
    }

    /// <summary>段落里的一行：开头像列表、引用、标题或代码围栏的，加反斜杠。</summary>
    static string EscapeLineStart(string line)
    {
        var lead = line.Length - line.TrimStart().Length;
        if (lead >= line.Length) return line;
        var c = line[lead];
        if (c == '`' && line.AsSpan(lead).StartsWith("```")) return line.Insert(lead, "\\");
        return c is '-' or '+' or '>' or '＞' or '•' or '·' || char.IsAsciiDigit(c) ? line.Insert(lead, "\\") : line;
    }

    static string Inlines(IReadOnlyList<MdInline> inlines, bool escapeAll)
    {
        var sb = new StringBuilder();
        foreach (var x in inlines)
        {
            switch (x.Kind)
            {
                case MdInlineKind.Text:
                    sb.Append(escapeAll ? EscapeAll(x.Text) : x.Text);
                    break;
                case MdInlineKind.Bold:
                    sb.Append(Wrap("**", Inlines(x.Children ?? [], escapeAll)));
                    break;
                case MdInlineKind.Italic:
                    sb.Append(Wrap("*", Inlines(x.Children ?? [], escapeAll)));
                    break;
                case MdInlineKind.Strike:
                    sb.Append(Wrap("~~", Inlines(x.Children ?? [], escapeAll)));
                    break;
                case MdInlineKind.Highlight:
                    sb.Append(Wrap("==", Inlines(x.Children ?? [], escapeAll)));
                    break;
                case MdInlineKind.Code:
                    // 带反引号的代码写不出来，当普通文字
                    sb.Append(x.Text.Length > 0 && !x.Text.Contains('`') ? "`" + x.Text + "`" : EscapeAll(x.Text));
                    break;
                case MdInlineKind.Link:
                    var label = Inlines(x.Children ?? [], escapeAll);
                    var target = x.Target ?? "";
                    if (LiteMarkdown.PlainOf(x.Children ?? []) == target && LiteMarkdown.AutoLinkLength(target, 0, target.Length) == target.Length)
                        sb.Append(target);
                    else sb.Append('[').Append(label).Append("](").Append(target).Append(')');
                    break;
                case MdInlineKind.Ref:
                    sb.Append("[[").Append(x.Text).Append("]]");
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>加上成对的标记；开头结尾的空白挪到标记外面（"** 字**" 不算加粗）。</summary>
    static string Wrap(string marker, string inner)
    {
        var trimmed = inner.Trim();
        if (trimmed.Length == 0) return inner;
        var lead = inner[..(inner.Length - inner.TrimStart().Length)];
        var trail = inner[inner.TrimEnd().Length..];
        return lead + marker + trimmed + marker + trail;
    }

    static string EscapeAll(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            if (LiteMarkdown.IsEscapable(c, legacy: false)) sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    // ---------- 自动链接 ----------

    /// <summary>文字里的 http(s) 网址解析时会自动变成链接：先把它们变成链接，比较和写出时才对得上（代码块保持原样）。</summary>
    static MdBlock Linkify(MdBlock block) =>
        block.Kind == MdBlockKind.CodeBlock
            ? block
            : block with { Lines = block.Lines.Select(l => (IReadOnlyList<MdInline>)Linkify(LiteMarkdown.Normalize(l))).ToList() };

    static List<MdInline> Linkify(IReadOnlyList<MdInline> inlines)
    {
        var result = new List<MdInline>();
        foreach (var x in inlines)
        {
            if (x.Kind == MdInlineKind.Text) SplitLinks(x.Text, result);
            else if (x.Kind is MdInlineKind.Link or MdInlineKind.Code or MdInlineKind.Ref || x.Children is null) result.Add(x);
            else result.Add(x with { Children = Linkify(x.Children) });
        }
        return result;
    }

    static void SplitLinks(string s, List<MdInline> output)
    {
        var from = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] is not ('h' or 'H') || i > 0 && char.IsAsciiLetterOrDigit(s[i - 1])) continue;
            var n = LiteMarkdown.AutoLinkLength(s, i, s.Length);
            if (n == 0) continue;
            if (i > from) output.Add(new MdInline(MdInlineKind.Text, s[from..i]));
            var url = s.Substring(i, n);
            output.Add(new MdInline(MdInlineKind.Link, Target: url, Children: [new MdInline(MdInlineKind.Text, url)]));
            i += n - 1;
            from = i + 1;
        }
        if (from < s.Length) output.Add(new MdInline(MdInlineKind.Text, from == 0 ? s : s[from..]));
    }
}
