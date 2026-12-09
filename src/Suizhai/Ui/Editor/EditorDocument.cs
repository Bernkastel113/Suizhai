using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Suizhai.Core.Markup;

namespace Suizhai.Ui.Editor;

/// <summary>编辑器排版用的颜色和字号（按当前主题、阅读字号取一次；换主题或字号后整篇重排）。</summary>
internal sealed record EditorStyle(double BaseSize, Brush Highlight, Brush Link, Brush QuoteLine, FontFamily CodeFont,
    Brush? CodeBlockBack = null, Brush? CodeBlockBorder = null)
{
    public static readonly FontFamily DefaultCodeFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");
    static readonly Brush DefaultCodeBack = new SolidColorBrush(Color.FromRgb(0xF2, 0xEF, 0xE7));
    static readonly Brush DefaultCodeBorder = new SolidColorBrush(Color.FromRgb(0xDF, 0xDA, 0xCE));

    public Brush EffectiveCodeBlockBack => CodeBlockBack ?? DefaultCodeBack;
    public Brush EffectiveCodeBlockBorder => CodeBlockBorder ?? DefaultCodeBorder;

    public static EditorStyle FromResources(FrameworkElement owner, double? fontSize = null)
    {
        Brush Find(string key, Color fallback) => owner.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
        var size = fontSize ?? (owner.TryFindResource("ReadingFontSize") is double d ? d : 16);
        return new EditorStyle(size, Find("MarkerSoftBrush", Color.FromRgb(0xFB, 0xE3, 0xB1)), Find("BrandBrush", Color.FromRgb(0x2F, 0x6F, 0x5E)),
            Find("ControlLineBrush", Colors.Gray), DefaultCodeFont,
            Find("CanvasBrush", Color.FromRgb(0xF2, 0xEF, 0xE7)), Find("LineBrush", Color.FromRgb(0xDF, 0xDA, 0xCE)));
    }
}

/// <summary>
/// 富文本编辑器的内容和摘录正文（Markdown 子集）之间的转换。格式只用 WPF 自己会保存、复制、撤销的属性表示，
/// 这样编辑器自带的复制粘贴、拖动、撤销都不会把格式弄丢：
/// 标题＝段落里的文字字号放大并且半粗；引用＝段落左边框；列表＝WPF 的 List；加粗＝字重；斜体＝FontStyle；
/// 删除线＝TextDecorations；划重点＝文字底色；代码＝等宽字体；链接＝Hyperlink；摘录引用＝地址以 suizhai-ref: 开头的 Hyperlink。
/// </summary>
internal static class EditorDocument
{
    public const string RefScheme = "suizhai-ref";

    static readonly Thickness ParagraphMargin = new(0, 0, 0, 10);
    static readonly Thickness QuoteBorder = new(3, 0, 0, 0);
    static readonly Thickness QuotePadding = new(12, 2, 0, 2);
    static readonly Thickness CodeBlockBorder = new(1);
    static readonly Thickness CodeBlockPadding = new(12, 8, 12, 8);

    // ---------- 正文 → 编辑器 ----------

    /// <summary>把解析好的块排成编辑器里的段落、列表。没有内容时给一个空段落（光标要有地方放）。</summary>
    public static List<Block> Build(IReadOnlyList<MdBlock> blocks, EditorStyle style, Func<string, string?>? refLabel)
    {
        var result = new List<Block>();
        List? list = null;
        foreach (var block in blocks)
        {
            if (block.Kind is MdBlockKind.Bullet or MdBlockKind.Ordered)
            {
                var marker = block.Kind == MdBlockKind.Bullet ? TextMarkerStyle.Disc : TextMarkerStyle.Decimal;
                if (list is null || list.MarkerStyle != marker)
                {
                    list = NewList(marker);
                    if (marker == TextMarkerStyle.Decimal) list.StartIndex = Math.Max(1, block.Number);
                    result.Add(list);
                }
                var item = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
                AddInlines(item.Inlines, block.Lines[0], style, refLabel);
                list.ListItems.Add(new ListItem(item));
                continue;
            }
            list = null;
            var p = new Paragraph { Margin = ParagraphMargin };
            if (block.Kind == MdBlockKind.CodeBlock)
            {
                for (var i = 0; i < block.Lines.Count; i++)
                {
                    if (i > 0) p.Inlines.Add(new LineBreak());
                    var codeText = LiteMarkdown.PlainOf(block.Lines[i]);
                    if (codeText.Length > 0) p.Inlines.Add(new Run(codeText));
                }
                MakeCodeBlock(p, style, block.Language);
                result.Add(p);
                continue;
            }
            for (var i = 0; i < block.Lines.Count; i++)
            {
                if (i > 0) p.Inlines.Add(new LineBreak());
                AddInlines(p.Inlines, block.Lines[i], style, refLabel);
            }
            if (block.Kind == MdBlockKind.Heading) MakeHeading(p, block.Number, style.BaseSize);
            else if (block.Kind == MdBlockKind.Quote) MakeQuote(p, style);
            result.Add(p);
        }
        if (result.Count == 0) result.Add(new Paragraph { Margin = ParagraphMargin });
        return result;
    }

    public static List NewList(TextMarkerStyle marker) =>
        new() { MarkerStyle = marker, Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(24, 0, 0, 0) };

    /// <summary>标题：段落和里面的文字都设成标题字号、半粗（文字上也设，粘贴、拆段时格式跟着文字走）。</summary>
    public static void MakeHeading(Paragraph p, int level, double baseSize)
    {
        var size = ThemeService.HeadingSize(baseSize, level);
        p.FontSize = size;
        p.FontWeight = FontWeights.SemiBold;
        p.Margin = new Thickness(0, 6, 0, 8);
        foreach (var run in Runs(p)) { run.FontSize = size; if (run.FontWeight < FontWeights.Bold) run.FontWeight = FontWeights.SemiBold; }
    }

    public static void MakeQuote(Paragraph p, EditorStyle style)
    {
        p.BorderThickness = QuoteBorder;
        p.Padding = QuotePadding;
        p.BorderBrush = style.QuoteLine;
    }

    public static void MakeCodeBlock(Paragraph p, EditorStyle style, string language = "")
    {
        p.BorderThickness = CodeBlockBorder;
        p.Padding = CodeBlockPadding;
        p.BorderBrush = style.EffectiveCodeBlockBorder;
        p.Background = style.EffectiveCodeBlockBack;
        p.FontFamily = style.CodeFont;
        p.Margin = ParagraphMargin;
        p.Tag = language ?? "";
        foreach (var run in Runs(p)) run.FontFamily = style.CodeFont;
    }

    static IEnumerable<Run> Runs(TextElement element) => element switch
    {
        Run run => [run],
        Paragraph p => p.Inlines.SelectMany(i => Runs(i)),
        Span span => span.Inlines.SelectMany(i => Runs(i)),
        _ => [],
    };

    static void AddInlines(InlineCollection target, IReadOnlyList<MdInline> inlines, EditorStyle style, Func<string, string?>? refLabel) =>
        AddInlines(target, inlines, style, refLabel, default);

    static void AddInlines(InlineCollection target, IReadOnlyList<MdInline> inlines, EditorStyle style, Func<string, string?>? refLabel, RunFormat format)
    {
        foreach (var x in inlines)
        {
            switch (x.Kind)
            {
                case MdInlineKind.Bold:
                    AddInlines(target, x.Children ?? [], style, refLabel, format with { Bold = true });
                    break;
                case MdInlineKind.Italic:
                    AddInlines(target, x.Children ?? [], style, refLabel, format with { Italic = true });
                    break;
                case MdInlineKind.Strike:
                    AddInlines(target, x.Children ?? [], style, refLabel, format with { Strike = true });
                    break;
                case MdInlineKind.Highlight:
                    AddInlines(target, x.Children ?? [], style, refLabel, format with { Highlight = style.Highlight });
                    break;
                case MdInlineKind.Code:
                    if (x.Text.Length > 0) target.Add((format with { Code = style.CodeFont }).Apply(new Run(x.Text)));
                    break;
                case MdInlineKind.Link:
                    var link = NewLink(x.Target ?? "", style);
                    AddInlines(link.Inlines, x.Children ?? [], style, refLabel, format);
                    target.Add(link);
                    break;
                case MdInlineKind.Ref:
                    target.Add(NewRef(x.Text, refLabel?.Invoke(x.Text) ?? x.Text, style));
                    break;
                default:
                    if (x.Text.Length > 0) target.Add(format.Apply(new Run(x.Text)));
                    break;
            }
        }
    }

    public static Hyperlink NewLink(string url, EditorStyle style)
    {
        var link = new Hyperlink { Foreground = style.Link, ToolTip = url + "\nCtrl+单击打开" };
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)) link.NavigateUri = uri;
        return link;
    }

    /// <summary>摘录引用：显示成一段带点状下划线的文字，整体选中、整体删除。</summary>
    public static Hyperlink NewRef(string raw, string label, EditorStyle style)
    {
        var link = new Hyperlink(new Run(label))
        {
            Foreground = style.Link, ToolTip = "引用的摘录：Ctrl+单击打开",
            NavigateUri = new Uri($"{RefScheme}:{Uri.EscapeDataString(raw)}"),
            TextDecorations = new TextDecorationCollection
            {
                new TextDecoration(TextDecorationLocation.Underline, new Pen(style.Link, 1) { DashStyle = DashStyles.Dot }, 2,
                    TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel),
            },
        };
        return link;
    }

    /// <summary>这个 Hyperlink 是摘录引用的话返回括号里的原文。</summary>
    public static string? RefRaw(Hyperlink link) =>
        link.NavigateUri is { } uri && uri.Scheme == RefScheme ? Uri.UnescapeDataString(uri.OriginalString[(RefScheme.Length + 1)..]) : null;

    // ---------- 编辑器 → 正文 ----------

    /// <summary>读取范围：整篇、只要 [From, To) 这一段，或者整篇去掉这一段。</summary>
    public readonly record struct Range(TextPointer? From, TextPointer? To, bool Exclude)
    {
        public static readonly Range All = new(null, null, false);
        public bool IsAll => From is null || To is null;
    }

    /// <summary>读出编辑器里的内容。baseSize 是正文字号（判断标题级别用）。</summary>
    public static List<MdBlock> Read(FlowDocument doc, double baseSize, Range range) =>
        new Reader(baseSize, range).Read(doc.Blocks);

    /// <summary>一小段文字和它带的格式。</summary>
    internal readonly record struct Segment(string Text, Marks Marks, string? Link, string? Ref);

    [Flags]
    internal enum Marks { None = 0, Bold = 1, Highlight = 2, Italic = 4, Strike = 8, Code = 16 }

    sealed class Reader(double baseSize, Range range)
    {
        readonly List<MdBlock> _blocks = [];

        public List<MdBlock> Read(BlockCollection blocks)
        {
            foreach (var block in blocks) ReadBlock(block, null, 0);
            return _blocks;
        }

        /// <summary>list：在列表里时是列表的种类；number：这一项的序号。</summary>
        void ReadBlock(Block block, MdBlockKind? list, int number)
        {
            switch (block)
            {
                case Paragraph p:
                    ReadParagraph(p, list, number);
                    break;
                case List l:
                    var kind = l.MarkerStyle is TextMarkerStyle.Decimal or TextMarkerStyle.LowerLatin or TextMarkerStyle.UpperLatin
                        or TextMarkerStyle.LowerRoman or TextMarkerStyle.UpperRoman ? MdBlockKind.Ordered : MdBlockKind.Bullet;
                    var n = Math.Max(1, l.StartIndex);
                    foreach (var item in l.ListItems)
                    {
                        var before = _blocks.Count;
                        foreach (var inner in item.Blocks) ReadBlock(inner, kind, n);
                        if (_blocks.Count > before) n++;
                    }
                    break;
                case Section s:
                    foreach (var inner in s.Blocks) ReadBlock(inner, list, number);
                    break;
                case Table t:
                    foreach (var group in t.RowGroups)
                    foreach (var row in group.Rows)
                    foreach (var cell in row.Cells)
                    foreach (var inner in cell.Blocks)
                        ReadBlock(inner, list, number);
                    break;
            }
        }

        void ReadParagraph(Paragraph p, MdBlockKind? list, int number)
        {
            if (!range.IsAll && !Overlaps(p.ContentStart, p.ContentEnd)) return;
            var lines = new List<List<Segment>> { new() };
            var heading = list is null ? HeadingLevel(p) : 0;
            foreach (var inline in p.Inlines) ReadInline(inline, Marks.None, null, lines, heading > 0);

            var built = lines.Select(BuildLine).ToList();
            if (list is { } listKind || heading > 0)
            {
                // 列表项、标题只有一行：换行变成空格
                var joined = Join(built);
                if (LiteMarkdown.PlainOf(joined).Trim().Length == 0) return;
                _blocks.Add(new MdBlock(list ?? MdBlockKind.Heading, [Trim(joined)], list is null ? heading : number));
                return;
            }
            if (list is null && IsCodeBlock(p))
            {
                var rawLines = new List<IReadOnlyList<MdInline>>();
                foreach (var segLine in lines)
                {
                    var text = string.Concat(segLine.Select(s => s.Text));
                    rawLines.Add(text.Length > 0 ? [new MdInline(MdInlineKind.Text, text)] : []);
                }
                if (rawLines.Count > 0)
                    _blocks.Add(new MdBlock(MdBlockKind.CodeBlock, rawLines) { Language = p.Tag as string ?? "" });
                return;
            }
            var kind = IsQuote(p) ? MdBlockKind.Quote : MdBlockKind.Paragraph;
            // 段落里的空行把它分成几段（Markdown 里空行就是分段）
            var current = new List<IReadOnlyList<MdInline>>();
            foreach (var line in built)
            {
                if (LiteMarkdown.PlainOf(line).Trim().Length == 0)
                {
                    Flush();
                    continue;
                }
                current.Add(TrimEnd(line));
            }
            Flush();

            void Flush()
            {
                if (current.Count > 0) _blocks.Add(new MdBlock(kind, current.ToList()));
                current.Clear();
            }
        }

        bool Overlaps(TextPointer start, TextPointer end)
        {
            if (range.Exclude) return !(start.CompareTo(range.From) >= 0 && end.CompareTo(range.To) <= 0);
            return start.CompareTo(range.To) < 0 && end.CompareTo(range.From) > 0 || start.CompareTo(range.From) == 0 && end.CompareTo(range.To) == 0;
        }

        int HeadingLevel(Paragraph p) => EditorDocument.HeadingLevel(p, baseSize);

        void ReadInline(Inline inline, Marks marks, string? link, List<List<Segment>> lines, bool inHeading)
        {
            switch (inline)
            {
                case Run run:
                    var text = Clip(run);
                    if (text.Length == 0) return;
                    lines[^1].Add(new Segment(text.Replace("\r", "").Replace('\n', ' '), marks | RunMarks(run, inHeading), link, null));
                    break;
                case LineBreak br:
                    if (range.IsAll || Inside(br.ElementStart)) lines.Add([]);
                    break;
                case Hyperlink hl when RefRaw(hl) is { } raw:
                    // 摘录引用是一个整体：碰到选择范围就算在里面（排除时整个排除）
                    var hit = range.IsAll || (range.Exclude ? !Touches(hl) : Touches(hl));
                    if (hit) lines[^1].Add(new Segment("", Marks.None, null, raw));
                    break;
                case Span span:
                    var spanMarks = marks | SpanMarks(span, inHeading);
                    var spanLink = link;
                    if (span is Hyperlink { NavigateUri: { } uri } && LiteMarkdown.IsSafeUrl(uri.OriginalString)) spanLink = uri.OriginalString;
                    foreach (var child in span.Inlines) ReadInline(child, spanMarks, spanLink, lines, inHeading);
                    break;
            }
        }

        bool Touches(Hyperlink hl) =>
            hl.ContentStart.CompareTo(range.To) < 0 && hl.ContentEnd.CompareTo(range.From) > 0;

        bool Inside(TextPointer p) =>
            range.Exclude ? !(p.CompareTo(range.From) >= 0 && p.CompareTo(range.To) < 0) : p.CompareTo(range.From) >= 0 && p.CompareTo(range.To) < 0;

        /// <summary>Run 里落在读取范围内的文字。</summary>
        string Clip(Run run)
        {
            var text = run.Text;
            if (range.IsAll) return text;
            var start = run.ContentStart;
            int Offset(TextPointer p) => Math.Clamp(start.GetOffsetToPosition(p), 0, text.Length);
            var from = range.From!.CompareTo(start) <= 0 ? 0 : Offset(range.From);
            var to = range.To!.CompareTo(run.ContentEnd) >= 0 ? text.Length : Offset(range.To);
            if (to < from) to = from;
            return range.Exclude ? text[..from] + text[to..] : text[from..to];
        }

        static Marks RunMarks(Run run, bool inHeading)
        {
            var marks = SpanMarks(run, inHeading);
            if (run.FontWeight >= (inHeading ? FontWeights.Bold : FontWeights.SemiBold)) marks |= Marks.Bold;
            if (run.FontStyle != FontStyles.Normal) marks |= Marks.Italic;
            if (IsCode(run.FontFamily)) marks |= Marks.Code;
            return marks;
        }

        /// <summary>只看这个元素自己设的底色、删除线（这两个属性不往下继承）。</summary>
        static Marks SpanMarks(Inline inline, bool inHeading)
        {
            var marks = Marks.None;
            if (IsHighlightBackground(inline.Background)) marks |= Marks.Highlight;
            if (inline.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Strikethrough) == true) marks |= Marks.Strike;
            return marks;
        }

        static bool IsCode(FontFamily family) => IsCodeFont(family);
    }

    /// <summary>判断底色是不是有效的划重点底色（忽略透明和从网页/Word 粘贴过来的纯白/近白/纯黑中性页面底色）。</summary>
    internal static bool IsHighlightBackground(Brush? brush)
    {
        if (brush is null) return false;
        if (brush is not SolidColorBrush solid) return true;
        var c = solid.Color;
        if (c.A == 0) return false;
        var max = Math.Max(c.R, Math.Max(c.G, c.B));
        var min = Math.Min(c.R, Math.Min(c.G, c.B));
        var neutral = max - min <= 12;
        if (c.R >= 245 && c.G >= 245 && c.B >= 245) return false;
        if (neutral && c.R >= 242 && c.G >= 242 && c.B >= 242) return false;
        if (neutral && c.R <= 24 && c.G <= 24 && c.B <= 24) return false;
        return true;
    }

    /// <summary>是否是编辑器识别的等宽代码字体。</summary>
    internal static bool IsCodeFont(FontFamily family)
    {
        var source = family.Source;
        return source.StartsWith("Cascadia", StringComparison.OrdinalIgnoreCase)
               || source.StartsWith("Consolas", StringComparison.OrdinalIgnoreCase)
               || source.StartsWith("Courier", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 段落的标题级别（0 表示不是标题）：段落自己设了字号就看段落，否则看第一段有字的文字；
    /// 比正文大、又是半粗以上，按放大的倍数对应到一二三级。
    /// </summary>
    public static int HeadingLevel(Paragraph p, double baseSize)
    {
        double size;
        FontWeight weight;
        if (p.ReadLocalValue(TextElement.FontSizeProperty) is double local)
        {
            size = local;
            weight = p.FontWeight;
        }
        else
        {
            var run = FirstRun(p.Inlines);
            size = run?.FontSize ?? p.FontSize;
            weight = run?.FontWeight ?? p.FontWeight;
        }
        if (weight < FontWeights.SemiBold || baseSize <= 0) return 0;
        var ratio = size / baseSize;
        if (ratio >= (ThemeService.HeadingScale[1] + ThemeService.HeadingScale[2]) / 2) return 1;
        if (ratio >= (ThemeService.HeadingScale[2] + ThemeService.HeadingScale[3]) / 2) return 2;
        return ratio >= (ThemeService.HeadingScale[3] + 1) / 2 ? 3 : 0;
    }

    public static bool IsQuote(Paragraph p) => p.BorderThickness.Left >= 2;

    public static bool IsCodeBlock(Paragraph p) =>
        p.BorderThickness.Left == 1 && p.BorderThickness.Top == 1 && p.BorderThickness.Right == 1 && p.BorderThickness.Bottom == 1
        && IsCodeFont(p.FontFamily);

    static Run? FirstRun(InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            if (inline is Run { Text.Length: > 0 } run && run.Text.Trim().Length > 0) return run;
            if (inline is Span span && FirstRun(span.Inlines) is { } inner) return inner;
        }
        return null;
    }

    /// <summary>取消标题：段落和文字的字号、字重恢复成跟随正文。</summary>
    public static void ClearHeading(Paragraph p)
    {
        p.ClearValue(TextElement.FontSizeProperty);
        p.ClearValue(TextElement.FontWeightProperty);
        p.Margin = ParagraphMargin;
        foreach (var run in Runs(p))
        {
            run.ClearValue(TextElement.FontSizeProperty);
            if (run.FontWeight == FontWeights.SemiBold) run.ClearValue(TextElement.FontWeightProperty);
        }
    }

    public static void ClearQuote(Paragraph p)
    {
        p.ClearValue(Block.BorderThicknessProperty);
        p.ClearValue(Block.PaddingProperty);
        p.ClearValue(Block.BorderBrushProperty);
    }

    public static void ClearCodeBlock(Paragraph p)
    {
        p.ClearValue(Block.BorderThicknessProperty);
        p.ClearValue(Block.PaddingProperty);
        p.ClearValue(Block.BorderBrushProperty);
        p.ClearValue(TextElement.BackgroundProperty);
        p.ClearValue(TextElement.FontFamilyProperty);
        p.ClearValue(FrameworkContentElement.TagProperty);
        p.Margin = ParagraphMargin;
        foreach (var run in Runs(p)) run.ClearValue(TextElement.FontFamilyProperty);
    }

    public static Thickness NormalParagraphMargin => ParagraphMargin;

    // ---------- 一行文字 → 行内元素 ----------

    static readonly Marks[] Nesting = [Marks.Bold, Marks.Highlight, Marks.Italic, Marks.Strike];

    /// <summary>连续带某种格式的最长一串有几段。</summary>
    static int LongestRun(List<Segment> segments, Marks mark)
    {
        int best = 0, current = 0;
        foreach (var s in segments)
        {
            current = s.Marks.HasFlag(mark) ? current + 1 : 0;
            best = Math.Max(best, current);
        }
        return best;
    }

    internal static IReadOnlyList<MdInline> BuildLine(List<Segment> segments)
    {
        var result = new List<MdInline>();
        var i = 0;
        while (i < segments.Count)
        {
            var s = segments[i];
            if (s.Ref is { } raw)
            {
                result.Add(new MdInline(MdInlineKind.Ref, raw));
                i++;
                continue;
            }
            // 同一个链接的连续几段合在一起
            var j = i;
            while (j < segments.Count && segments[j].Ref is null && segments[j].Link == s.Link) j++;
            var group = segments.GetRange(i, j - i);
            var inner = BuildMarks(group, Nesting);
            if (s.Link is { } url) result.Add(new MdInline(MdInlineKind.Link, Target: url, Children: inner));
            else result.AddRange(inner);
            i = j;
        }
        return LiteMarkdown.Normalize(result);
    }

    /// <summary>
    /// 把连续带同一格式的几段包起来。覆盖得最长的格式放在最外层（"~~这是**重点**内容~~" 而不是把删除线拆成三段），
    /// 一样长时按加粗、划重点、斜体、删除线的顺序。
    /// </summary>
    static List<MdInline> BuildMarks(List<Segment> segments, IReadOnlyList<Marks> remaining)
    {
        var result = new List<MdInline>();
        var present = remaining.Where(m => segments.Any(s => s.Marks.HasFlag(m))).ToList();
        if (present.Count == 0)
        {
            foreach (var s in segments)
                result.Add(s.Marks.HasFlag(Marks.Code) ? new MdInline(MdInlineKind.Code, s.Text) : new MdInline(MdInlineKind.Text, s.Text));
            return result;
        }
        var mark = present.OrderByDescending(m => LongestRun(segments, m)).First();
        var rest = present.Where(m => m != mark).ToList();
        var i = 0;
        while (i < segments.Count)
        {
            var on = segments[i].Marks.HasFlag(mark);
            var j = i;
            while (j < segments.Count && segments[j].Marks.HasFlag(mark) == on) j++;
            var inner = BuildMarks(segments.GetRange(i, j - i), rest);
            if (on)
            {
                var kind = mark switch
                {
                    Marks.Bold => MdInlineKind.Bold,
                    Marks.Highlight => MdInlineKind.Highlight,
                    Marks.Italic => MdInlineKind.Italic,
                    _ => MdInlineKind.Strike,
                };
                result.Add(new MdInline(kind, Children: inner));
            }
            else result.AddRange(inner);
            i = j;
        }
        return result;
    }

    static IReadOnlyList<MdInline> Join(List<IReadOnlyList<MdInline>> lines)
    {
        var joined = new List<MdInline>();
        foreach (var line in lines.Where(l => l.Count > 0))
        {
            if (joined.Count > 0) joined.Add(new MdInline(MdInlineKind.Text, " "));
            joined.AddRange(line);
        }
        return LiteMarkdown.Normalize(joined);
    }

    static IReadOnlyList<MdInline> Trim(IReadOnlyList<MdInline> line) => TrimEnd(TrimStart(line));

    static IReadOnlyList<MdInline> TrimStart(IReadOnlyList<MdInline> line)
    {
        if (line.Count == 0 || line[0] is not { Kind: MdInlineKind.Text } first) return line;
        var trimmed = first.Text.TrimStart();
        var list = line.ToList();
        if (trimmed.Length == 0) list.RemoveAt(0);
        else list[0] = first with { Text = trimmed };
        return list;
    }

    static IReadOnlyList<MdInline> TrimEnd(IReadOnlyList<MdInline> line)
    {
        if (line.Count == 0 || line[^1] is not { Kind: MdInlineKind.Text } last) return line;
        var trimmed = last.Text.TrimEnd();
        var list = line.ToList();
        if (trimmed.Length == 0) list.RemoveAt(list.Count - 1);
        else list[^1] = last with { Text = trimmed };
        return list;
    }
}
