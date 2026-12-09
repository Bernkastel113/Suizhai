using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Suizhai.Core.Markup;
using Segment = Suizhai.Ui.Editor.EditorDocument.Segment;
using Marks = Suizhai.Ui.Editor.EditorDocument.Marks;

namespace Suizhai.Ui.Editor;

/// <summary>
/// 从网页复制来的 HTML（剪贴板的 CF_HTML 格式）转成正文的块：只保留标题、加粗、斜体、删除线、划重点、代码、链接、
/// 列表、引用，其余样式（字体、颜色、表格等）丢掉，文字留下。
/// </summary>
internal static partial class HtmlClipboard
{
    [GeneratedRegex(@"<(/?)([a-zA-Z][a-zA-Z0-9]*)([^>]*?)(/?)>|<!--.*?-->|<!\[CDATA\[.*?\]\]>|<![^>]*>", RegexOptions.Singleline)]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"([a-zA-Z-]+)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))")]
    private static partial Regex AttributePattern();

    public static List<MdBlock> ToBlocks(string clipboardHtml)
    {
        var html = Fragment(clipboardHtml);
        var builder = new Builder();
        var skip = 0;
        var pos = 0;
        foreach (Match m in TagPattern().Matches(html))
        {
            if (m.Index > pos && skip == 0) builder.Text(WebUtility.HtmlDecode(html[pos..m.Index]));
            pos = m.Index + m.Length;
            if (!m.Groups[2].Success) continue;   // 注释、<!DOCTYPE>
            var name = m.Groups[2].Value.ToLowerInvariant();
            var closing = m.Groups[1].Value == "/";
            var selfClosing = m.Groups[4].Value == "/" || name is "br" or "img" or "hr" or "meta" or "link" or "input";
            if (name is "script" or "style" or "head" or "title" or "noscript" or "template")
            {
                if (!selfClosing) skip = Math.Max(0, skip + (closing ? -1 : 1));
                continue;
            }
            if (skip > 0) continue;
            if (closing) builder.Close(name);
            else
            {
                var attributes = Attributes(m.Groups[3].Value);
                builder.Open(name, attributes);
                if (selfClosing) builder.Close(name);
            }
        }
        if (pos < html.Length && skip == 0) builder.Text(WebUtility.HtmlDecode(html[pos..]));
        return builder.Finish();
    }

    /// <summary>CF_HTML 前面有一段 "Version:… StartFragment:…" 的说明，复制的内容在两个注释标记之间。</summary>
    static string Fragment(string html)
    {
        var start = html.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase);
        var end = html.IndexOf("<!--EndFragment-->", StringComparison.OrdinalIgnoreCase);
        if (start >= 0 && end > start) return html[(start + "<!--StartFragment-->".Length)..end];
        var body = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        return body >= 0 ? html[body..] : html;
    }

    static Dictionary<string, string> Attributes(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in AttributePattern().Matches(text))
            result[m.Groups[1].Value] = WebUtility.HtmlDecode(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value);
        return result;
    }

    sealed class Builder
    {
        readonly List<MdBlock> _blocks = [];
        readonly List<(string Tag, Marks Marks, string? Link)> _inline = [];
        readonly List<string> _containers = [];
        List<List<Segment>> _lines = [[]];
        MdBlockKind _kind = MdBlockKind.Paragraph;
        int _level;
        int _pre;

        /// <summary>每层列表的种类和下一项的序号。</summary>
        readonly List<(bool Ordered, int Next)> _lists = [];

        Marks CurrentMarks => _inline.Aggregate(Marks.None, (m, x) => m | x.Marks);
        string? CurrentLink => _inline.LastOrDefault(x => x.Link is not null).Link;

        public void Text(string text)
        {
            if (text.Length == 0) return;
            if (_pre > 0)
            {
                var parts = text.Replace("\r\n", "\n").Split('\n');
                for (var i = 0; i < parts.Length; i++)
                {
                    if (i > 0) _lines.Add([]);
                    if (parts[i].Length > 0) _lines[^1].Add(new Segment(parts[i], CurrentMarks, CurrentLink, null));
                }
                return;
            }
            // HTML 里连续的空白算一个空格
            var collapsed = Regex.Replace(text, @"[ \t\r\n\f​]+", " ");
            if (collapsed == " " && (_lines[^1].Count == 0 || _lines[^1][^1].Text.EndsWith(' '))) return;
            _lines[^1].Add(new Segment(collapsed, CurrentMarks, CurrentLink, null));
        }

        public void Open(string tag, Dictionary<string, string> attributes)
        {
            switch (tag)
            {
                case "p" or "div" or "section" or "article" or "header" or "footer" or "figure" or "figcaption" or "tr" or "table" or "dd" or "dt":
                    EndBlock();
                    break;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    EndBlock();
                    _kind = MdBlockKind.Heading;
                    _level = Math.Min(3, tag[1] - '0');
                    break;
                case "blockquote":
                    EndBlock();
                    _containers.Add("blockquote");
                    break;
                case "ul" or "ol":
                    EndBlock();
                    var start = attributes.TryGetValue("start", out var s) && int.TryParse(s, out var n) ? n : 1;
                    _lists.Add((tag == "ol", start));
                    break;
                case "li":
                    EndBlock();
                    if (_lists.Count == 0) _lists.Add((false, 1));
                    _kind = _lists[^1].Ordered ? MdBlockKind.Ordered : MdBlockKind.Bullet;
                    _level = _lists[^1].Next;
                    _lists[^1] = (_lists[^1].Ordered, _lists[^1].Next + 1);
                    break;
                case "br":
                    _lines.Add([]);
                    break;
                case "pre":
                    EndBlock();
                    _pre++;
                    _kind = MdBlockKind.CodeBlock;
                    break;
                default:
                    _inline.Add((tag, InlineMarks(tag, attributes), tag == "a" && attributes.TryGetValue("href", out var href) && LiteMarkdown.IsSafeUrl(href.Trim()) ? href.Trim() : null));
                    break;
            }
        }

        static Marks InlineMarks(string tag, Dictionary<string, string> attributes)
        {
            var marks = tag switch
            {
                "b" or "strong" => Marks.Bold,
                "i" or "em" or "cite" => Marks.Italic,
                "s" or "strike" or "del" => Marks.Strike,
                "mark" => Marks.Highlight,
                "code" or "kbd" or "samp" or "tt" => Marks.Code,
                _ => Marks.None,
            };
            // Google 文档等用 style 表示格式
            if (attributes.TryGetValue("style", out var style))
            {
                var css = style.ToLowerInvariant().Replace(" ", "");
                if (Regex.IsMatch(css, @"font-weight:(bold|[6-9]00)")) marks |= Marks.Bold;
                if (css.Contains("font-style:italic")) marks |= Marks.Italic;
                if (css.Contains("line-through")) marks |= Marks.Strike;
                if (Regex.IsMatch(css, @"font-weight:(normal|[1-4]00)")) marks &= ~Marks.Bold;
            }
            return marks;
        }

        public void Close(string tag)
        {
            switch (tag)
            {
                case "p" or "div" or "section" or "article" or "header" or "footer" or "figure" or "figcaption" or "tr" or "table" or "dd" or "dt"
                    or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "li":
                    EndBlock();
                    break;
                case "blockquote":
                    EndBlock();
                    if (_containers.LastIndexOf("blockquote") is var i and >= 0) _containers.RemoveAt(i);
                    break;
                case "ul" or "ol":
                    EndBlock();
                    if (_lists.Count > 0) _lists.RemoveAt(_lists.Count - 1);
                    break;
                case "pre":
                    EndBlock();
                    _pre = Math.Max(0, _pre - 1);
                    break;
                case "br" or "img" or "hr":
                    break;
                default:
                    RemoveInline(tag);
                    break;
            }
        }

        void RemoveInline(string tag)
        {
            var i = _inline.FindLastIndex(x => x.Tag == tag);
            if (i >= 0) _inline.RemoveRange(i, _inline.Count - i);
        }

        void EndBlock()
        {
            var lines = _lines.Select(l => EditorDocument.BuildLine(l)).ToList();
            var kind = _kind == MdBlockKind.Paragraph && _containers.Contains("blockquote") ? MdBlockKind.Quote : _kind;
            if (kind == MdBlockKind.CodeBlock)
            {
                var rawLines = _lines.Select(l => string.Concat(l.Select(s => s.Text))).ToList();
                while (rawLines.Count > 0 && rawLines[0].Length == 0) rawLines.RemoveAt(0);
                while (rawLines.Count > 0 && rawLines[^1].Length == 0) rawLines.RemoveAt(rawLines.Count - 1);
                if (rawLines.Count > 0)
                    _blocks.Add(new MdBlock(MdBlockKind.CodeBlock,
                        rawLines.Select(r => (IReadOnlyList<MdInline>)(r.Length > 0 ? [new MdInline(MdInlineKind.Text, r)] : [])).ToList()));
            }
            else if (kind is MdBlockKind.Heading or MdBlockKind.Bullet or MdBlockKind.Ordered)
            {
                var joined = new List<MdInline>();
                foreach (var line in lines.Where(l => LiteMarkdown.PlainOf(l).Trim().Length > 0))
                {
                    if (joined.Count > 0) joined.Add(new MdInline(MdInlineKind.Text, " "));
                    joined.AddRange(line);
                }
                if (joined.Count > 0) _blocks.Add(new MdBlock(kind, [Trim(LiteMarkdown.Normalize(joined))], _level));
            }
            else
            {
                var current = new List<IReadOnlyList<MdInline>>();
                foreach (var line in lines)
                {
                    if (LiteMarkdown.PlainOf(line).Trim().Length == 0)
                    {
                        if (current.Count > 0) _blocks.Add(new MdBlock(kind, current.ToList()));
                        current.Clear();
                        continue;
                    }
                    current.Add(Trim(line));
                }
                if (current.Count > 0) _blocks.Add(new MdBlock(kind, current.ToList()));
            }
            _lines = [[]];
            _kind = MdBlockKind.Paragraph;
            _level = 0;
        }

        static IReadOnlyList<MdInline> Trim(IReadOnlyList<MdInline> line)
        {
            var list = line.ToList();
            if (list.Count > 0 && list[0] is { Kind: MdInlineKind.Text } first) list[0] = first with { Text = first.Text.TrimStart() };
            if (list.Count > 0 && list[^1] is { Kind: MdInlineKind.Text } last) list[^1] = last with { Text = last.Text.TrimEnd() };
            return LiteMarkdown.Normalize(list);
        }

        public List<MdBlock> Finish()
        {
            EndBlock();
            return _blocks;
        }
    }
}
