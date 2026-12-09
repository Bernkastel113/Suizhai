using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Suizhai.Ui.Editor;

/// <summary>格式命令：加粗、斜体、删除线、划重点、代码、链接、标题、引用、列表。都可以 Ctrl+Z 撤销。</summary>
public sealed partial class MarkupEditor
{
    /// <summary>编辑器不支持的格式（下划线、对齐、字号、上下标、缩进）：让快捷键失效，并交给窗口处理（例如摘录库的 Ctrl+R、Ctrl+E）。</summary>
    void DisableUnsupportedCommands()
    {
        foreach (var command in new RoutedUICommand[]
                 {
                     EditingCommands.ToggleUnderline, EditingCommands.AlignCenter, EditingCommands.AlignLeft, EditingCommands.AlignRight,
                     EditingCommands.AlignJustify, EditingCommands.IncreaseFontSize, EditingCommands.DecreaseFontSize,
                     EditingCommands.ToggleSuperscript, EditingCommands.ToggleSubscript, EditingCommands.IncreaseIndentation,
                     EditingCommands.DecreaseIndentation,
                 })
            CommandBindings.Add(new CommandBinding(command, (_, e) => e.Handled = true, (_, e) =>
            {
                e.CanExecute = false;
                e.Handled = true;
            }));
        // 列表命令执行后把列表的缩进、间距统一成排版时的样子
        CommandBindings.Add(new CommandBinding(EditingCommands.ToggleBullets, (_, _) => ToggleList(TextMarkerStyle.Disc), CanFormat));
        CommandBindings.Add(new CommandBinding(EditingCommands.ToggleNumbering, (_, _) => ToggleList(TextMarkerStyle.Decimal), CanFormat));
    }

    void CanFormat(object sender, CanExecuteRoutedEventArgs e)
    {
        e.CanExecute = !IsReadOnly;
        e.Handled = true;
    }

    /// <summary>一组修改算撤销的一步。</summary>
    void Change(Action action)
    {
        BeginChange();
        try { action(); }
        finally { EndChange(); }
    }

    /// <summary>段落格式改完后（段落可能被挪进、挪出列表），重新选中原来选着的那几段。</summary>
    void Reselect(List<Paragraph> paragraphs, bool hadSelection)
    {
        if (!hadSelection || paragraphs.Count == 0 || paragraphs[0].ContentStart.Paragraph is null) return;
        Selection.Select(paragraphs[0].ContentStart, paragraphs[^1].ContentEnd);
    }

    // ---------- 行内格式 ----------

    public void ToggleBold()
    {
        if (IsReadOnly) return;
        var heading = CaretParagraph is { } p && EditorDocument.HeadingLevel(p, _style.BaseSize) > 0;
        // 标题本身是半粗：标题里的加粗是"粗体"
        var on = AllRuns(r => r.FontWeight >= (heading ? FontWeights.Bold : FontWeights.SemiBold));
        Selection.ApplyPropertyValue(TextElement.FontWeightProperty, on ? heading ? FontWeights.SemiBold : FontWeights.Normal : FontWeights.Bold);
    }

    public void ToggleItalic()
    {
        if (IsReadOnly) return;
        var on = AllRuns(r => r.FontStyle != FontStyles.Normal);
        Selection.ApplyPropertyValue(TextElement.FontStyleProperty, on ? FontStyles.Normal : FontStyles.Italic);
    }

    public void ToggleStrike()
    {
        if (IsReadOnly) return;
        var on = AllRuns(r => HasStrike(r));
        Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, on ? null : TextDecorations.Strikethrough);
    }

    public void ToggleHighlight()
    {
        if (IsReadOnly) return;
        var on = AllRuns(r => HasBackground(r));
        Selection.ApplyPropertyValue(TextElement.BackgroundProperty, on ? null : _style.Highlight);
    }

    public void ToggleCode()
    {
        if (IsReadOnly) return;
        var on = AllRuns(r => EditorDocument.IsCodeFont(r.FontFamily));
        Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, on ? Document.FontFamily : _style.CodeFont);
    }

    static bool HasStrike(Inline inline)
    {
        for (DependencyObject? d = inline; d is Inline i; d = i.Parent)
            if (i.TextDecorations?.Any(x => x.Location == TextDecorationLocation.Strikethrough) == true) return true;
        return false;
    }

    static bool HasBackground(Inline inline)
    {
        for (DependencyObject? d = inline; d is Inline i; d = i.Parent)
            if (EditorDocument.IsHighlightBackground(i.Background)) return true;
        return false;
    }

    /// <summary>选中的文字是不是都带某种格式（没选中时看光标前的文字）。</summary>
    bool AllRuns(Func<Run, bool> test)
    {
        if (Selection.IsEmpty)
            return CaretPosition.Parent is Run run ? test(run) : CaretPosition.GetAdjacentElement(LogicalDirection.Backward) is Run before && test(before);
        var any = false;
        foreach (var run in RunsIn(Selection.Start, Selection.End))
        {
            if (run.Text.Trim().Length == 0) continue;
            any = true;
            if (!test(run)) return false;
        }
        return any;
    }

    /// <summary>和 [start, end) 有交集的所有 Run。</summary>
    IEnumerable<Run> RunsIn(TextPointer start, TextPointer end)
    {
        for (var p = start; p is not null && p.CompareTo(end) < 0; p = p.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (p.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text && p.Parent is Run run) yield return run;
        }
    }

    // ---------- 链接 ----------

    /// <summary>Ctrl+K：选中文字就把它变成链接；光标在链接里就改地址（留空去掉链接）；什么都没选就插入网址。</summary>
    public void EditLink()
    {
        if (IsReadOnly || OwnerWindow is not { } owner) return;
        var existing = LinkAt(Selection.Start);
        if (existing is null && SelectionContainsLink())
        {
            System.Media.SystemSounds.Beep.Play();
            return;
        }
        var initial = existing?.NavigateUri?.OriginalString ?? ClipboardUrl() ?? "https://";
        var url = TextPromptWindow.Ask(owner, existing is null ? "插入链接" : "修改链接", "网址（http、https 或 mailto 开头）", initial, allowEmpty: existing is not null);
        Focus();
        if (url is null) return;
        if (existing is not null)
        {
            Change(() =>
            {
                if (url.Length == 0) Unlink(existing);
                else if (Core.Markup.LiteMarkdown.IsSafeUrl(url)) existing.NavigateUri = new Uri(url);
            });
            return;
        }
        if (!Core.Markup.LiteMarkdown.IsSafeUrl(url))
        {
            System.Media.SystemSounds.Beep.Play();
            return;
        }
        Change(() =>
        {
            if (!Selection.IsEmpty && Selection.Start.Paragraph is { } p && p == Selection.End.Paragraph)
            {
                if (SelectionContainsLink()) return;
                Hyperlink link;
                try
                {
                    link = new Hyperlink(Selection.Start, Selection.End);
                    link.NavigateUri = new Uri(url);
                    link.Foreground = _style.Link;
                    link.ToolTip = url + "\nCtrl+单击打开";
                }
                catch (ArgumentException)
                {
                    var label = Selection.Text;
                    Selection.Text = "";
                    link = EditorDocument.NewLink(url, _style);
                    link.Inlines.Add(new Run(string.IsNullOrEmpty(label) ? url : label));
                    var pos = Selection.Start.GetInsertionPosition(LogicalDirection.Forward);
                    if (pos.Parent is Run or Paragraph or Span) InsertInline(link, pos);
                }
                CaretPosition = link.ElementEnd;
            }
            else
            {
                var at = Selection.IsEmpty ? CaretPosition : Selection.End;
                var position = at.GetInsertionPosition(LogicalDirection.Forward);
                if (AnyLinkAt(position)) return;
                var link = EditorDocument.NewLink(url, _style);
                link.Inlines.Add(new Run(url));
                if (position.Parent is Run or Paragraph or Span) InsertInline(link, position);
                CaretPosition = link.ElementEnd;
            }
        });
    }

    static string? ClipboardUrl()
    {
        try { return Clipboard.ContainsText() && Clipboard.GetText().Trim() is var t && Core.Markup.LiteMarkdown.IsSafeUrl(t) ? t : null; }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }

    /// <summary>选区起点、终点或内部是否包含任意 Hyperlink（含普通链接和摘录引用），防止 WPF 嵌套抛异常。</summary>
    internal bool SelectionContainsLink()
    {
        if (AnyLinkAt(Selection.Start) || AnyLinkAt(Selection.End)) return true;
        if (Selection.IsEmpty && Selection.Start.GetInsertionPosition(LogicalDirection.Forward) is { } ins && AnyLinkAt(ins))
            return true;
        var p = Selection.Start;
        while (p is not null && p.CompareTo(Selection.End) < 0)
        {
            if (p.GetPointerContext(LogicalDirection.Forward) is TextPointerContext.ElementStart or TextPointerContext.ElementEnd
                && p.GetAdjacentElement(LogicalDirection.Forward) is Hyperlink)
                return true;
            p = p.GetNextContextPosition(LogicalDirection.Forward);
        }
        return false;
    }

    static bool AnyLinkAt(TextPointer p)
    {
        for (var d = p.Parent; d is not null and not Paragraph; d = (d as TextElement)?.Parent)
            if (d is Hyperlink) return true;
        return false;
    }

    /// <summary>光标所在的普通链接（不含摘录引用）。</summary>
    static Hyperlink? LinkAt(TextPointer p)
    {
        for (var d = p.Parent; d is not null and not Paragraph; d = (d as TextElement)?.Parent)
            if (d is Hyperlink hl && EditorDocument.RefRaw(hl) is null) return hl;
        return null;
    }

    /// <summary>去掉链接，文字（连同格式）留下。</summary>
    static void Unlink(Hyperlink link)
    {
        var inlines = link.Inlines.ToList();
        foreach (var inline in inlines)
        {
            link.Inlines.Remove(inline);
            link.SiblingInlines.InsertBefore(link, inline);
        }
        link.SiblingInlines.Remove(link);
    }

    /// <summary>在某个位置插入一个行内元素（在 Run 中间就把 Run 拆开）。</summary>
    static void InsertInline(Inline inline, TextPointer position)
    {
        if (position.Parent is Run run)
        {
            var offset = run.ContentStart.GetOffsetToPosition(position);
            var text = run.Text;
            if (offset <= 0) run.SiblingInlines.InsertBefore(run, inline);
            else if (offset >= text.Length) run.SiblingInlines.InsertAfter(run, inline);
            else
            {
                var tail = new Run(text[offset..]);
                CopyFormat(run, tail);
                run.Text = text[..offset];
                run.SiblingInlines.InsertAfter(run, tail);
                run.SiblingInlines.InsertBefore(tail, inline);
            }
        }
        else if (position.Parent is Paragraph p) p.Inlines.Add(inline);
        else if (position.Parent is Span span) span.Inlines.Add(inline);
    }

    static void CopyFormat(Run from, Run to)
    {
        foreach (var dp in new DependencyProperty[]
                 {
                     TextElement.FontWeightProperty, TextElement.FontStyleProperty, TextElement.FontSizeProperty, TextElement.FontFamilyProperty,
                     TextElement.BackgroundProperty, Inline.TextDecorationsProperty, TextElement.ForegroundProperty,
                 })
        {
            var value = from.ReadLocalValue(dp);
            if (value != DependencyProperty.UnsetValue) to.SetValue(dp, value);
        }
    }

    // ---------- 段落格式 ----------

    /// <summary>光标所在的段落。</summary>
    Paragraph? CaretParagraph => CaretPosition.Paragraph;

    /// <summary>选中范围涉及的所有段落（包括列表项里的）。</summary>
    List<Paragraph> SelectedParagraphs()
    {
        var first = Selection.Start.Paragraph;
        var last = Selection.End.Paragraph;
        var result = new List<Paragraph>();
        var inside = false;
        foreach (var p in AllParagraphs(Document.Blocks))
        {
            if (p == first) inside = true;
            if (inside) result.Add(p);
            if (p == last) break;
        }
        if (result.Count == 0 && first is not null) result.Add(first);
        return result;
    }

    static IEnumerable<Paragraph> AllParagraphs(BlockCollection blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph p:
                    yield return p;
                    break;
                case List l:
                    foreach (var item in l.ListItems)
                    foreach (var inner in AllParagraphs(item.Blocks))
                        yield return inner;
                    break;
                case Section s:
                    foreach (var inner in AllParagraphs(s.Blocks)) yield return inner;
                    break;
            }
        }
    }

    static bool InList(Paragraph p) => p.Parent is ListItem;

    /// <summary>设成某一级标题（0 表示正文）；已经是这一级就恢复成正文。列表项先移出列表。</summary>
    public void SetHeading(int level)
    {
        if (IsReadOnly) return;
        var paragraphs = SelectedParagraphs();
        if (paragraphs.Count == 0) return;
        var all = level > 0 && paragraphs.All(p => EditorDocument.HeadingLevel(p, _style.BaseSize) == level);
        var hadSelection = !Selection.IsEmpty;
        Change(() =>
        {
            if (level > 0 && paragraphs.Any(InList)) RemoveFromList();
            foreach (var p in SelectedParagraphs())
            {
                EditorDocument.ClearHeading(p);
                if (level > 0 && !all)
                {
                    EditorDocument.ClearQuote(p);
                    EditorDocument.ClearCodeBlock(p);
                    EditorDocument.MakeHeading(p, level, _style.BaseSize);
                }
            }
        });
        Reselect(paragraphs, hadSelection);
        // 接着打的字也用这一级标题的字号
        if (Selection.IsEmpty && CaretParagraph is { } caret)
        {
            var heading = EditorDocument.HeadingLevel(caret, _style.BaseSize);
            Selection.ApplyPropertyValue(TextElement.FontSizeProperty, heading > 0 ? ThemeService.HeadingSize(_style.BaseSize, heading) : _style.BaseSize);
            Selection.ApplyPropertyValue(TextElement.FontWeightProperty, heading > 0 ? FontWeights.SemiBold : FontWeights.Normal);
        }
    }

    public void ToggleQuote()
    {
        if (IsReadOnly) return;
        var paragraphs = SelectedParagraphs();
        if (paragraphs.Count == 0) return;
        var all = paragraphs.All(EditorDocument.IsQuote);
        var hadSelection = !Selection.IsEmpty;
        Change(() =>
        {
            if (!all && paragraphs.Any(InList)) RemoveFromList();
            foreach (var p in SelectedParagraphs())
            {
                if (all) EditorDocument.ClearQuote(p);
                else
                {
                    EditorDocument.ClearHeading(p);
                    EditorDocument.ClearCodeBlock(p);
                    EditorDocument.MakeQuote(p, _style);
                }
            }
        });
        Reselect(paragraphs, hadSelection);
    }

    public void ToggleCodeBlock()
    {
        if (IsReadOnly) return;
        var paragraphs = SelectedParagraphs();
        if (paragraphs.Count == 0) return;
        var all = paragraphs.All(EditorDocument.IsCodeBlock);
        var hadSelection = !Selection.IsEmpty;
        Change(() =>
        {
            if (!all && paragraphs.Any(InList)) RemoveFromList();
            foreach (var p in SelectedParagraphs())
            {
                if (all) EditorDocument.ClearCodeBlock(p);
                else
                {
                    EditorDocument.ClearHeading(p);
                    EditorDocument.ClearQuote(p);
                    EditorDocument.MakeCodeBlock(p, _style);
                }
            }
        });
        Reselect(paragraphs, hadSelection);
    }

    /// <summary>无序 / 有序列表：选中的段落都在这种列表里就移出，否则变成这种列表。</summary>
    public void ToggleList(TextMarkerStyle marker)
    {
        if (IsReadOnly) return;
        var paragraphs = SelectedParagraphs();
        if (paragraphs.Count == 0) return;
        var all = paragraphs.All(p => p.Parent is ListItem { List: { } l } && IsMarker(l, marker));
        var hadSelection = !Selection.IsEmpty;
        Change(() =>
        {
            if (all)
            {
                RemoveFromList();
                return;
            }
            foreach (var p in paragraphs)
            {
                EditorDocument.ClearHeading(p);
                EditorDocument.ClearQuote(p);
                EditorDocument.ClearCodeBlock(p);
            }
            // 已经在另一种列表里：改列表的样式就行
            if (paragraphs.All(InList))
            {
                foreach (var list in paragraphs.Select(p => ((ListItem)p.Parent).List).Distinct()) list.MarkerStyle = marker;
                return;
            }
            if (paragraphs.Any(InList)) RemoveFromList();
            WrapInList(paragraphs, marker);
        });
        Reselect(paragraphs, hadSelection);
    }

    static bool IsMarker(List l, TextMarkerStyle marker) =>
        marker == TextMarkerStyle.Decimal ? l.MarkerStyle == TextMarkerStyle.Decimal : l.MarkerStyle != TextMarkerStyle.Decimal;

    /// <summary>把几个相邻的普通段落放进一个新列表。</summary>
    void WrapInList(List<Paragraph> paragraphs, TextMarkerStyle marker)
    {
        var blocks = paragraphs.Where(p => p.Parent is FlowDocument or Section).ToList();
        if (blocks.Count == 0) return;
        var list = EditorDocument.NewList(marker);
        var siblings = blocks[0].SiblingBlocks!;
        siblings.InsertBefore(blocks[0], list);
        foreach (var p in blocks)
        {
            p.SiblingBlocks!.Remove(p);
            p.Margin = new Thickness(0, 0, 0, 2);
            list.ListItems.Add(new ListItem(p));
        }
        CaretPosition = blocks[^1].ContentEnd;
    }

    /// <summary>把选中的列表项移出列表，变成普通段落（列表在中间断开）。</summary>
    void RemoveFromList()
    {
        foreach (var p in SelectedParagraphs().Where(InList).ToList())
        {
            var item = (ListItem)p.Parent;
            var list = item.List;
            var index = list.ListItems.ToList().IndexOf(item);
            var after = list.ListItems.Skip(index + 1).ToList();
            var siblings = list.SiblingBlocks!;
            // 拆成：前面的列表 + 这一段 + 后面的列表
            Block anchor = list;
            foreach (var block in item.Blocks.ToList())
            {
                item.Blocks.Remove(block);
                if (block is Paragraph moved) moved.Margin = EditorDocument.NormalParagraphMargin;
                siblings.InsertAfter(anchor, block);
                anchor = block;
            }
            list.ListItems.Remove(item);
            if (after.Count > 0)
            {
                var tail = EditorDocument.NewList(list.MarkerStyle);
                if (list.MarkerStyle == TextMarkerStyle.Decimal) tail.StartIndex = list.StartIndex + index + 1;
                foreach (var rest in after)
                {
                    list.ListItems.Remove(rest);
                    tail.ListItems.Add(rest);
                }
                siblings.InsertAfter(anchor, tail);
            }
            if (list.ListItems.Count == 0) siblings.Remove(list);
        }
    }
}
