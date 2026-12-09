using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Suizhai.Core.Markup;
using Suizhai.Core.Search;

namespace Suizhai.Ui;

/// <summary>
/// 把摘录正文（纯文本 + 一小部分 Markdown，见 <see cref="LiteMarkdown"/>）排成阅读视图用的 FlowDocument。
/// 颜色、字体都用资源引用，换主题、改阅读字体时立即跟着变。搜索词在文字里用琥珀色标出。
/// </summary>
internal sealed class MarkupRenderer
{
    readonly IReadOnlyList<string> _terms;
    readonly Action<string>? _openLink;
    readonly Action<string>? _openRef;
    readonly Func<string, string?>? _refLabel;

    /// <summary>标出的搜索命中（按出现顺序），用来滚到第一处、统计数量。</summary>
    public List<TextElement> Hits { get; } = [];

    MarkupRenderer(string query, Action<string>? openLink, Action<string>? openRef, Func<string, string?>? refLabel)
    {
        _terms = SearchQuery.SplitTerms(query);
        _openLink = openLink;
        _openRef = openRef;
        _refLabel = refLabel;
    }

    /// <param name="openLink">点了链接（http、https、mailto）。</param>
    /// <param name="openRef">点了 [[摘录引用]]，参数是括号里的原文。</param>
    /// <param name="refLabel">摘录引用显示成什么（例如被引用那条的开头）；返回 null 时显示原文。</param>
    public static (FlowDocument Document, List<TextElement> Hits) Render(string body, string query,
        Action<string>? openLink = null, Action<string>? openRef = null, Func<string, string?>? refLabel = null)
    {
        var renderer = new MarkupRenderer(query, openLink, openRef, refLabel);
        return (renderer.Build(body), renderer.Hits);
    }

    FlowDocument Build(string body)
    {
        var doc = new FlowDocument { PagePadding = new Thickness(12, 10, 12, 10), TextAlignment = TextAlignment.Left };
        doc.SetResourceReference(FlowDocument.FontFamilyProperty, "ReadingFont");
        doc.SetResourceReference(FlowDocument.FontSizeProperty, "ReadingFontSize");
        doc.SetResourceReference(FlowDocument.LineHeightProperty, "ReadingLineHeight");
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "InkBrush");
        doc.SetResourceReference(FlowDocument.BackgroundProperty, "PageBrush");

        var blocks = LiteMarkdown.Parse(body);
        if (blocks.Count == 0)
        {
            var empty = new Paragraph(new Run("（空白）"));
            empty.SetResourceReference(TextElement.ForegroundProperty, "MutedBrush");
            doc.Blocks.Add(empty);
            return doc;
        }

        List? list = null;
        foreach (var block in blocks)
        {
            if (block.Kind is MdBlockKind.Bullet or MdBlockKind.Ordered)
            {
                var marker = block.Kind == MdBlockKind.Bullet ? TextMarkerStyle.Disc : TextMarkerStyle.Decimal;
                if (list is null || list.MarkerStyle != marker)
                {
                    list = new List { MarkerStyle = marker, Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(24, 0, 0, 0) };
                    if (marker == TextMarkerStyle.Decimal) list.StartIndex = Math.Max(1, block.Number);
                    doc.Blocks.Add(list);
                }
                list.ListItems.Add(new ListItem(Paragraph(block, bottom: 2)));
                continue;
            }
            list = null;
            if (block.Kind == MdBlockKind.Heading)
            {
                var heading = Paragraph(block, bottom: 8);
                heading.Margin = new Thickness(0, doc.Blocks.Count > 0 ? 6 : 0, 0, 8);
                heading.FontWeight = FontWeights.SemiBold;
                heading.SetResourceReference(TextElement.FontSizeProperty, block.Number switch { 1 => "ReadingH1Size", 2 => "ReadingH2Size", _ => "ReadingH3Size" });
                doc.Blocks.Add(heading);
            }
            else if (block.Kind == MdBlockKind.CodeBlock)
            {
                var code = new Paragraph
                {
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),
                    Margin = new Thickness(0, 0, 0, 12),
                    Padding = new Thickness(12, 8, 12, 8),
                    BorderThickness = new Thickness(1),
                };
                code.SetResourceReference(TextElement.BackgroundProperty, "CanvasBrush");
                code.SetResourceReference(Block.BorderBrushProperty, "LineBrush");
                for (var i = 0; i < block.Lines.Count; i++)
                {
                    if (i > 0) code.Inlines.Add(new LineBreak());
                    var raw = LiteMarkdown.PlainOf(block.Lines[i]);
                    if (raw.Length > 0) AddText(code.Inlines, raw);
                }
                doc.Blocks.Add(code);
            }
            else if (block.Kind == MdBlockKind.Quote)
            {
                var section = new Section
                {
                    BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 2, 0, 2), Margin = new Thickness(0, 0, 0, 12),
                };
                section.SetResourceReference(Section.BorderBrushProperty, "ControlLineBrush");
                section.SetResourceReference(TextElement.ForegroundProperty, "InkSecondaryBrush");
                section.Blocks.Add(Paragraph(block, bottom: 0));
                doc.Blocks.Add(section);
            }
            else doc.Blocks.Add(Paragraph(block, bottom: 12));
        }
        return doc;
    }

    Paragraph Paragraph(MdBlock block, double bottom)
    {
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, bottom) };
        for (var i = 0; i < block.Lines.Count; i++)
        {
            if (i > 0) p.Inlines.Add(new LineBreak());
            AddInlines(p.Inlines, block.Lines[i]);
        }
        return p;
    }

    void AddInlines(InlineCollection target, IReadOnlyList<MdInline> inlines)
    {
        foreach (var inline in inlines)
        {
            switch (inline.Kind)
            {
                case MdInlineKind.Bold:
                    var bold = new Bold();
                    AddInlines(bold.Inlines, inline.Children ?? []);
                    target.Add(bold);
                    break;
                case MdInlineKind.Italic:
                    var italic = new Italic();
                    AddInlines(italic.Inlines, inline.Children ?? []);
                    target.Add(italic);
                    break;
                case MdInlineKind.Strike:
                    var strike = new Span { TextDecorations = TextDecorations.Strikethrough };
                    AddInlines(strike.Inlines, inline.Children ?? []);
                    target.Add(strike);
                    break;
                case MdInlineKind.Highlight:
                    var mark = new Span();
                    mark.SetResourceReference(TextElement.BackgroundProperty, "MarkerSoftBrush");
                    AddInlines(mark.Inlines, inline.Children ?? []);
                    target.Add(mark);
                    break;
                case MdInlineKind.Code:
                    var code = new Span { FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI") };
                    code.SetResourceReference(TextElement.BackgroundProperty, "HoverBrush");
                    AddText(code.Inlines, inline.Text);
                    target.Add(code);
                    break;
                case MdInlineKind.Link:
                    var url = inline.Target ?? "";
                    var link = new Hyperlink { ToolTip = url, Cursor = Cursors.Hand, TextDecorations = null };
                    link.SetResourceReference(TextElement.ForegroundProperty, "BrandBrush");
                    link.Click += (_, e) =>
                    {
                        e.Handled = true;
                        _openLink?.Invoke(url);
                    };
                    AddInlines(link.Inlines, inline.Children ?? []);
                    target.Add(link);
                    break;
                case MdInlineKind.Ref:
                    var raw = inline.Text;
                    var label = _refLabel?.Invoke(raw) ?? raw;
                    if (_openRef is null)
                    {
                        AddText(target, label);
                        break;
                    }
                    var refLink = new Hyperlink { Cursor = Cursors.Hand, ToolTip = "打开这条摘录" };
                    refLink.SetResourceReference(TextElement.ForegroundProperty, "BrandBrush");
                    refLink.TextDecorations = new TextDecorationCollection
                    {
                        new TextDecoration(TextDecorationLocation.Underline, new Pen(Brushes.Gray, 1) { DashStyle = DashStyles.Dot }, 2,
                            TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel),
                    };
                    refLink.Click += (_, e) =>
                    {
                        e.Handled = true;
                        _openRef(raw);
                    };
                    AddText(refLink.Inlines, label);
                    target.Add(refLink);
                    break;
                default:
                    AddText(target, inline.Text);
                    break;
            }
        }
    }

    /// <summary>普通文字：搜索词命中的部分单独成一段，加上琥珀底色。</summary>
    void AddText(InlineCollection target, string text)
    {
        if (text.Length == 0) return;
        if (_terms.Count == 0)
        {
            target.Add(new Run(text));
            return;
        }
        var marks = new bool[text.Length];
        var any = false;
        foreach (var term in _terms)
            for (var i = text.IndexOf(term, StringComparison.OrdinalIgnoreCase); i >= 0;
                 i = text.IndexOf(term, i + Math.Max(1, term.Length), StringComparison.OrdinalIgnoreCase))
                for (var k = i; k < i + term.Length && k < text.Length; k++) marks[k] = any = true;
        if (!any)
        {
            target.Add(new Run(text));
            return;
        }
        for (var start = 0; start < text.Length;)
        {
            var end = start;
            while (end < text.Length && marks[end] == marks[start]) end++;
            var run = new Run(text[start..end]);
            if (marks[start])
            {
                run.SetResourceReference(TextElement.BackgroundProperty, "SearchHitBrush");
                Hits.Add(run);
            }
            target.Add(run);
            start = end;
        }
    }

    /// <summary>
    /// 阅读视图里点了某处，换算成编辑框里的大概位置：取点击位置前面的一小段文字，在原文里找离按比例估计的位置最近的那一处。
    /// </summary>
    public static int MapToSource(FlowDocument doc, TextPointer? pointer, string source)
    {
        if (pointer is null || source.Length == 0) return source.Length;
        var before = new TextRange(doc.ContentStart, pointer).Text.Replace("\r\n", "\n");
        var total = Math.Max(1, new TextRange(doc.ContentStart, doc.ContentEnd).Text.Replace("\r\n", "\n").Length);
        var lineStart = before.LastIndexOf('\n') + 1;
        var snippet = before[Math.Max(lineStart, before.Length - 12)..];
        var guess = (int)((long)before.Length * source.Length / total);
        if (snippet.Length == 0)
        {
            // 在一行的开头：找离估计位置最近的行首
            var lineAt = source.LastIndexOf('\n', Math.Clamp(guess, 0, source.Length - 1));
            return lineAt < 0 ? 0 : lineAt + 1;
        }
        var best = -1;
        for (var i = source.IndexOf(snippet, StringComparison.Ordinal); i >= 0; i = source.IndexOf(snippet, i + 1, StringComparison.Ordinal))
            if (best < 0 || Math.Abs(i - guess) < Math.Abs(best - guess)) best = i;
        return best < 0 ? Math.Clamp(guess, 0, source.Length) : best + snippet.Length;
    }
}
