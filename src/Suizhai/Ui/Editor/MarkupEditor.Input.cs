using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Suizhai.Core.Markup;

namespace Suizhai.Ui.Editor;

/// <summary>键盘、输入时的自动格式、摘录引用的整体删除、Ctrl+单击、复制粘贴和右键菜单。</summary>
public sealed partial class MarkupEditor
{
    /// <summary>复制时另外放一份原文（Markdown），在随摘里粘贴时格式一点不丢。</summary>
    public const string ClipboardFormat = "Suizhai.Markdown";

    // ---------- 键盘 ----------

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || IsReadOnly) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        if (mods == ModifierKeys.Control)
        {
            Action? action = key switch
            {
                Key.B => ToggleBold,
                Key.I => ToggleItalic,
                Key.H => ToggleHighlight,
                Key.K => EditLink,
                _ => null,
            };
            if (action is not null)
            {
                action();
                e.Handled = true;
            }
            return;
        }
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (key == Key.X) { ToggleStrike(); e.Handled = true; }
            else if (key == Key.V) { PastePlain(); e.Handled = true; }
            return;
        }
        if (mods == (ModifierKeys.Control | ModifierKeys.Alt) && key is >= Key.D0 and <= Key.D3 or >= Key.NumPad0 and <= Key.NumPad3)
        {
            SetHeading(key >= Key.NumPad0 ? key - Key.NumPad0 : key - Key.D0);
            e.Handled = true;
            return;
        }
        if (RefPopupOpen) return;

        switch (key)
        {
            case Key.Enter when mods == ModifierKeys.None:
                e.Handled = OnEnter();
                break;
            case Key.Enter when mods == ModifierKeys.Shift:
                // 标题、列表项只有一行
                e.Handled = CaretParagraph is { } p && (InList(p) || EditorDocument.HeadingLevel(p, _style.BaseSize) > 0);
                break;
            case Key.Back when mods == ModifierKeys.None:
                e.Handled = OnBackspace();
                break;
            case Key.Delete when mods == ModifierKeys.None:
                e.Handled = OnDelete();
                break;
        }
    }

    /// <summary>回车：标题末尾回车，新的一段是正文；空的引用、列表项上回车，退出引用、列表。</summary>
    bool OnEnter()
    {
        if (CaretParagraph is not { } p || !Selection.IsEmpty) return false;
        var empty = new TextRange(p.ContentStart, p.ContentEnd).Text.Trim().Length == 0 && !p.Inlines.OfType<Hyperlink>().Any();
        if (empty && InList(p))
        {
            Change(RemoveFromList);
            return true;
        }
        if (empty && EditorDocument.IsQuote(p))
        {
            Change(() => EditorDocument.ClearQuote(p));
            return true;
        }
        if (EditorDocument.IsCodeBlock(p))
        {
            if (empty)
            {
                Change(() => EditorDocument.ClearCodeBlock(p));
                return true;
            }
            // 代码块里末尾空行上按回车：退出代码块并新建普通段落；否则插行内换行留在代码块里
            var before = new TextRange(p.ContentStart, CaretPosition).Text;
            var endsBlankLine = IsAtEnd(CaretPosition, p) && before.EndsWith("\r\n", StringComparison.Ordinal);
            if (endsBlankLine)
            {
                Change(() =>
                {
                    if (p.Inlines.LastInline is LineBreak br) p.Inlines.Remove(br);
                    EditingCommands.EnterParagraphBreak.Execute(null, this);
                    if (CaretParagraph is { } next && next != p)
                    {
                        EditorDocument.ClearCodeBlock(next);
                        foreach (var run in next.Inlines.OfType<Run>().ToList()) next.Inlines.Remove(run);
                    }
                });
                Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, Document.FontFamily);
                return true;
            }
            EditingCommands.EnterLineBreak.Execute(null, this);
            return true;
        }
        if (EditorDocument.HeadingLevel(p, _style.BaseSize) > 0 && IsAtEnd(CaretPosition, p))
        {
            Change(() =>
            {
                EditingCommands.EnterParagraphBreak.Execute(null, this);
                if (CaretParagraph is { } next && next != p)
                {
                    EditorDocument.ClearHeading(next);
                    foreach (var run in next.Inlines.OfType<Run>().ToList()) next.Inlines.Remove(run);
                }
            });
            Selection.ApplyPropertyValue(TextElement.FontSizeProperty, _style.BaseSize);
            Selection.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Normal);
            return true;
        }
        return false;
    }

    static bool IsAtEnd(TextPointer caret, Paragraph p) =>
        caret.GetNextInsertionPosition(LogicalDirection.Forward) is not { } next || next.CompareTo(p.ContentEnd) > 0 || new TextRange(caret, p.ContentEnd).Text.Length == 0;

    static bool IsAtStart(TextPointer caret, Paragraph p) => new TextRange(p.ContentStart, caret).Text.Length == 0;

    /// <summary>退格：删掉前面整个摘录引用；在标题、引用的开头退格，先恢复成正文。</summary>
    internal bool OnBackspace()
    {
        if (!Selection.IsEmpty || CaretParagraph is not { } p) return false;
        var caret = CaretPosition;
        // 光标前面那个字在引用里（光标可能被 WPF 挪到了引用后面那段文字的开头，所以按前一个字判断）
        if (caret.GetNextInsertionPosition(LogicalDirection.Backward) is { } previous)
        {
            foreach (var hl in Refs(p))
            {
                if (previous.CompareTo(hl.ContentStart) < 0 || previous.CompareTo(hl.ContentEnd) >= 0) continue;
                Change(() => new TextRange(hl.ElementStart, hl.ElementEnd).Text = "");
                return true;
            }
        }
        if (IsAtStart(caret, p) && !InList(p))
        {
            if (EditorDocument.HeadingLevel(p, _style.BaseSize) > 0)
            {
                Change(() => EditorDocument.ClearHeading(p));
                return true;
            }
            if (EditorDocument.IsQuote(p))
            {
                Change(() => EditorDocument.ClearQuote(p));
                return true;
            }
            if (EditorDocument.IsCodeBlock(p))
            {
                Change(() => EditorDocument.ClearCodeBlock(p));
                return true;
            }
        }
        return false;
    }

    internal bool OnDelete()
    {
        if (!Selection.IsEmpty || CaretParagraph is not { } p) return false;
        var caret = CaretPosition;
        // 光标后面那个字在引用里
        if (caret.GetNextInsertionPosition(LogicalDirection.Forward) is not { } next) return false;
        foreach (var hl in Refs(p))
        {
            if (next.CompareTo(hl.ContentStart) <= 0 || caret.CompareTo(hl.ContentEnd) >= 0) continue;
            Change(() => new TextRange(hl.ElementStart, hl.ElementEnd).Text = "");
            return true;
        }
        return false;
    }

    static IEnumerable<Hyperlink> Refs(Paragraph p) => Links(p.Inlines).Where(h => EditorDocument.RefRaw(h) is not null);

    static IEnumerable<Hyperlink> Links(InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            if (inline is Hyperlink hl) yield return hl;
            else if (inline is Span span)
                foreach (var inner in Links(span.Inlines))
                    yield return inner;
        }
    }

    // ---------- 输入 ----------

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        if (!IsReadOnly && Selection.IsEmpty && e.Text.Length > 0 && CaretParagraph is { } p && InsertOutsideLink(p, e.Text))
        {
            e.Handled = true;
            return;
        }
        base.OnPreviewTextInput(e);
    }

    /// <summary>
    /// 光标在摘录引用里、或者在链接的末尾：打的字放到链接外面（不然会变成链接文字的一部分）。
    /// </summary>
    bool InsertOutsideLink(Paragraph p, string text)
    {
        var caret = CaretPosition;
        foreach (var hl in Links(p.Inlines))
        {
            var isRef = EditorDocument.RefRaw(hl) is not null;
            var atEnd = caret.CompareTo(hl.ContentEnd) >= 0 && caret.CompareTo(hl.ElementEnd) <= 0;
            var inside = caret.CompareTo(hl.ContentStart) >= 0 && caret.CompareTo(hl.ContentEnd) <= 0;
            if (!atEnd && !(isRef && inside)) continue;
            var before = isRef && caret.CompareTo(hl.ContentStart) <= 0 && !atEnd;
            Change(() =>
            {
                var run = new Run(text);
                if (before) hl.SiblingInlines.InsertBefore(hl, run);
                else hl.SiblingInlines.InsertAfter(hl, run);
                CaretPosition = run.ContentEnd;
            });
            return true;
        }
        return false;
    }

    /// <summary>刚打的最后一个字（打字之后、文字真正插进文档之前记下；撤销、粘贴不会经过这里）。</summary>
    char? _typedChar;

    /// <summary>
    /// 打字：RichTextBox 自己处理输入事件（标记为已处理），而且会把按键攒起来稍后才插进文档，
    /// 所以这里只记下打了什么（构造时用 handledEventsToo 订阅），等 TextChanged 时文字已经在文档里了再检查自动格式。
    /// </summary>
    void OnTextInputDone(object sender, TextCompositionEventArgs e)
    {
        if (!IsReadOnly && e.Text.Length > 0) _typedChar = e.Text[^1];
    }

    /// <summary>文字插进文档后（TextChanged）：刚打的是空格或标记字符，就检查要不要自动变成格式。</summary>
    void CheckTypedShortcut()
    {
        if (_typedChar is not { } c) return;
        _typedChar = null;
        if (IsReadOnly || !Selection.IsEmpty) return;
        // 在下一个按键处理之前、这次修改完成之后执行（不在 TextChanged 里直接改文档）
        if (c is ' ' or '　') Dispatcher.BeginInvoke(TryBlockShortcut, System.Windows.Threading.DispatcherPriority.Normal);
        else if (c is '*' or '~' or '=' or '`') Dispatcher.BeginInvoke(TryInlineShortcut, System.Windows.Threading.DispatcherPriority.Normal);
    }
    static readonly Regex BlockPattern = new(@"^(?:(?<bullet>[-*+])|(?<number>[0-9]{1,4})[.)]|(?<quote>[>＞])|(?<heading>#{1,3})|(?<codeblock>```(?<lang>[^\s`]*)))[ 　]$", RegexOptions.Compiled);

    /// <summary>在段落开头打 "- "、"1. "、"&gt; "、"# "、"``` " 加空格：变成列表、引用、标题或代码块。</summary>
    internal void TryBlockShortcut()
    {
        if (CaretParagraph is not { } p || InList(p) || EditorDocument.IsQuote(p) || EditorDocument.IsCodeBlock(p) || EditorDocument.HeadingLevel(p, _style.BaseSize) > 0) return;
        var caret = CaretPosition;
        var before = new TextRange(p.ContentStart, caret).Text;
        var m = BlockPattern.Match(before);
        if (!m.Success) return;
        Change(() =>
        {
            new TextRange(p.ContentStart, caret).Text = "";
            if (m.Groups["bullet"].Success) WrapInList([p], TextMarkerStyle.Disc);
            else if (m.Groups["number"].Success)
            {
                WrapInList([p], TextMarkerStyle.Decimal);
                if (p.Parent is ListItem { List: { } list } &&
                    int.TryParse(m.Groups["number"].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var start))
                    list.StartIndex = Math.Max(1, start);
            }
            else if (m.Groups["quote"].Success) EditorDocument.MakeQuote(p, _style);
            else if (m.Groups["codeblock"].Success) EditorDocument.MakeCodeBlock(p, _style, m.Groups["lang"].Value);
            else EditorDocument.MakeHeading(p, m.Groups["heading"].Length, _style.BaseSize);
            CaretPosition = p.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
        });
        var level = EditorDocument.HeadingLevel(p, _style.BaseSize);
        if (level > 0)
        {
            Selection.ApplyPropertyValue(TextElement.FontSizeProperty, ThemeService.HeadingSize(_style.BaseSize, level));
            Selection.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.SemiBold);
        }
        else if (EditorDocument.IsCodeBlock(p))
        {
            Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, _style.CodeFont);
        }
    }

    static readonly (Regex Pattern, int Marker, string Kind)[] InlinePatterns =
    [
        (new Regex(@"(?<![*\\])\*\*(?=[^\s*])(?<inner>[^*]+?)(?<=\S)\*\*$", RegexOptions.Compiled), 2, "bold"),
        (new Regex(@"(?<![*\\\d])\*(?=[^\s*])(?<inner>[^*]+?)(?<=[^\s*])\*$", RegexOptions.Compiled), 1, "italic"),
        (new Regex(@"(?<![~\\])~~(?=\S)(?<inner>[^~]+?)(?<=\S)~~$", RegexOptions.Compiled), 2, "strike"),
        (new Regex(@"(?<![=\\])==(?=\S)(?<inner>[^=]+?)(?<=\S)==$", RegexOptions.Compiled), 2, "mark"),
        (new Regex(@"(?<![`\\])`(?<inner>[^`]+)`$", RegexOptions.Compiled), 1, "code"),
    ];

    /// <summary>打完 "**字**"、"*字*"、"~~字~~"、"==字=="、"`字`" 的最后一个标记：去掉标记，变成对应格式。</summary>
    internal void TryInlineShortcut()
    {
        if (CaretParagraph is not { } p) return;
        var caret = CaretPosition;
        var line = new TextRange(p.ContentStart, caret).Text;
        line = line[(line.LastIndexOf('\n') + 1)..];
        foreach (var (pattern, marker, kind) in InlinePatterns)
        {
            var m = pattern.Match(line);
            if (!m.Success) continue;
            var start = Back(caret, m.Length);
            var innerStart = Back(caret, m.Length - marker);
            var innerEnd = Back(caret, marker);
            if (start is null || innerStart is null || innerEnd is null) return;
            Change(() =>
            {
                var inner = new TextRange(innerStart, innerEnd);
                new TextRange(innerEnd, caret).Text = "";
                new TextRange(start, innerStart).Text = "";
                switch (kind)
                {
                    case "bold": inner.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold); break;
                    case "italic": inner.ApplyPropertyValue(TextElement.FontStyleProperty, FontStyles.Italic); break;
                    case "strike": inner.ApplyPropertyValue(Inline.TextDecorationsProperty, TextDecorations.Strikethrough); break;
                    case "mark": inner.ApplyPropertyValue(TextElement.BackgroundProperty, _style.Highlight); break;
                    default: inner.ApplyPropertyValue(TextElement.FontFamilyProperty, _style.CodeFont); break;
                }
                CaretPosition = inner.End;
            });
            // 接着打的字不带这个格式
            switch (kind)
            {
                case "bold": Selection.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Normal); break;
                case "italic": Selection.ApplyPropertyValue(TextElement.FontStyleProperty, FontStyles.Normal); break;
                case "strike": Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, null); break;
                case "mark": Selection.ApplyPropertyValue(TextElement.BackgroundProperty, null); break;
                default: Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, Document.FontFamily); break;
            }
            return;
        }
    }

    /// <summary>从 p 往回数 chars 个字（只跨过行内元素的边界，不跨段落）。</summary>
    static TextPointer? Back(TextPointer p, int chars)
    {
        var q = p;
        while (chars > 0)
        {
            switch (q.GetPointerContext(LogicalDirection.Backward))
            {
                case TextPointerContext.Text:
                    var take = Math.Min(chars, q.GetTextRunLength(LogicalDirection.Backward));
                    q = q.GetPositionAtOffset(-take)!;
                    chars -= take;
                    break;
                case TextPointerContext.ElementStart when q.Parent is Paragraph:
                case TextPointerContext.None:
                    return null;
                default:
                    q = q.GetPositionAtOffset(-1);
                    if (q is null) return null;
                    break;
            }
        }
        return q;
    }

    // ---------- Ctrl+单击 ----------

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && GetPositionFromPoint(e.GetPosition(this), false) is { } p)
        {
            for (var d = p.Parent; d is TextElement element and not Paragraph; d = element.Parent)
            {
                if (d is not Hyperlink hl) continue;
                if (EditorDocument.RefRaw(hl) is { } raw) OpenRef?.Invoke(raw);
                else if (hl.NavigateUri is { } uri) OpenLink?.Invoke(uri.OriginalString);
                e.Handled = true;
                return;
            }
        }
        base.OnPreviewMouseLeftButtonDown(e);
    }

    // ---------- 复制、粘贴 ----------

    void OnCopying(object sender, DataObjectCopyingEventArgs e)
    {
        if (e.IsDragDrop || Selection.IsEmpty) return;
        var markdown = SelectedMarkdown;
        e.DataObject.SetData(DataFormats.UnicodeText, markdown);
        e.DataObject.SetData(ClipboardFormat, markdown);
    }

    void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (e.IsDragDrop) return;
        e.CancelCommand();
        if (IsReadOnly) return;
        Paste(e.DataObject, plain: false);
    }

    /// <summary>Ctrl+Shift+V：只粘贴文字，不要格式。</summary>
    public void PastePlain()
    {
        if (IsReadOnly) return;
        try
        {
            if (Clipboard.GetDataObject() is { } data) Paste(data, plain: true);
        }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    /// <summary>
    /// 粘贴：随摘自己复制的按原文；网页（HTML）、Word（RTF）只保留正文支持的格式；
    /// 不反序列化外部 XAML，其余当纯文字（不解析里面的 * # 等符号）。
    /// </summary>
    void Paste(IDataObject data, bool plain)
    {
        List<MdBlock>? blocks = null;
        try
        {
            if (!plain)
            {
                if (data.GetDataPresent(ClipboardFormat) && data.GetData(ClipboardFormat) is string markdown) blocks = LiteMarkdown.Parse(markdown).ToList();
                else if (data.GetDataPresent(DataFormats.Html) && data.GetData(DataFormats.Html) is string html) blocks = HtmlClipboard.ToBlocks(html);
                else if (data.GetDataPresent(DataFormats.Rtf) && data.GetData(DataFormats.Rtf) is string rtf) blocks = ReadRtf(rtf);
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException)
        {
            blocks = null;
        }
        if (blocks is not { Count: > 0 })
        {
            var text = data.GetDataPresent(DataFormats.UnicodeText) ? data.GetData(DataFormats.UnicodeText) as string : null;
            if (string.IsNullOrEmpty(text)) return;
            blocks = PlainBlocks(text);
        }
        InsertBlocks(blocks);
    }

    /// <summary>用 WPF 读进一个临时文档（RTF，按 Latin1 保持单字节转义不损坏），再按编辑器的规则读出格式。</summary>
    List<MdBlock> ReadRtf(string content)
    {
        var temp = new FlowDocument();
        var range = new TextRange(temp.ContentStart, temp.ContentEnd);
        using var stream = new MemoryStream(System.Text.Encoding.Latin1.GetBytes(content));
        range.Load(stream, DataFormats.Rtf);
        return EditorDocument.Read(temp, _style.BaseSize, EditorDocument.Range.All);
    }

    /// <summary>纯文字：空行分段，段落里的换行保留。</summary>
    static List<MdBlock> PlainBlocks(string text)
    {
        var blocks = new List<MdBlock>();
        var lines = new List<IReadOnlyList<MdInline>>();
        foreach (var raw in TextUtilNormalize(text).Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Trim().Length == 0)
            {
                if (lines.Count > 0) blocks.Add(new MdBlock(MdBlockKind.Paragraph, lines.ToList()));
                lines.Clear();
                continue;
            }
            lines.Add([new MdInline(MdInlineKind.Text, line)]);
        }
        if (lines.Count > 0) blocks.Add(new MdBlock(MdBlockKind.Paragraph, lines.ToList()));
        return blocks;
    }

    static string TextUtilNormalize(string text) => Core.TextUtil.NormalizeNewlines(text);

    /// <summary>在光标处（替换选中的部分）插入一组块：一段文字时接在当前段落里，多段时拆开当前段落。</summary>
    void InsertBlocks(IReadOnlyList<MdBlock> blocks)
    {
        if (blocks.Count == 0) return;
        // 一段没有格式的纯文字：直接打进去，沿用光标处的格式
        if (blocks is [{ Kind: MdBlockKind.Paragraph, Lines: [var only] }] && only.All(i => i.Kind == MdInlineKind.Text))
        {
            Change(() =>
            {
                Selection.Text = LiteMarkdown.PlainOf(only);
                Selection.Select(Selection.End, Selection.End);
            });
            return;
        }
        var temp = new FlowDocument { FontFamily = Document.FontFamily, FontSize = Document.FontSize, Foreground = Document.Foreground };
        foreach (var block in EditorDocument.Build(blocks, _style, RefLabel)) temp.Blocks.Add(block);
        // 最后一段不带段落结尾：粘贴后和光标后面的文字接在一起
        var lastParagraph = AllParagraphs(temp.Blocks).LastOrDefault();
        var source = new TextRange(temp.ContentStart, lastParagraph?.ContentEnd ?? temp.ContentEnd);
        using var stream = new MemoryStream();
        source.Save(stream, DataFormats.XamlPackage);
        stream.Position = 0;
        Change(() =>
        {
            Selection.Load(stream, DataFormats.XamlPackage);
            Selection.Select(Selection.End, Selection.End);
        });
    }

    // ---------- 右键菜单 ----------

    void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = ContextMenu ??= new ContextMenu();
        menu.Items.Clear();
        var editable = !IsReadOnly;
        if (editable) menu.Items.Add(Item("剪切", "Ctrl+X", () => ApplicationCommands.Cut.Execute(null, this), !Selection.IsEmpty));
        menu.Items.Add(Item("复制", "Ctrl+C", () => ApplicationCommands.Copy.Execute(null, this), !Selection.IsEmpty));
        if (editable)
        {
            menu.Items.Add(Item("粘贴", "Ctrl+V", () => ApplicationCommands.Paste.Execute(null, this)));
            menu.Items.Add(Item("粘贴为纯文本", "Ctrl+Shift+V", PastePlain));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("加粗", "Ctrl+B", ToggleBold));
            menu.Items.Add(Item("斜体", "Ctrl+I", ToggleItalic));
            menu.Items.Add(Item("删除线", "Ctrl+Shift+X", ToggleStrike));
            menu.Items.Add(Item("划重点", "Ctrl+H", ToggleHighlight));
            menu.Items.Add(Item("代码", "", ToggleCode));
            menu.Items.Add(ParagraphMenu());
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(LinkAt(Selection.Start) is null ? "插入链接…" : "修改链接…", "Ctrl+K", EditLink));
            if (RefSearch is not null) menu.Items.Add(Item("插入摘录引用", "[[", BeginRef));
        }
        ExtendMenu?.Invoke(menu);
        if (menu.Items.Count > 0 && menu.Items[^1] is Separator) menu.Items.RemoveAt(menu.Items.Count - 1);
    }

    /// <summary>"段落"子菜单：正文、三级标题、引用、两种列表。当前的打勾。</summary>
    MenuItem ParagraphMenu()
    {
        var parent = new MenuItem { Header = "段落" };
        foreach (var item in ParagraphItems()) parent.Items.Add(item);
        return parent;
    }

    internal List<Control> ParagraphItems()
    {
        var p = CaretParagraph;
        var level = p is null ? 0 : EditorDocument.HeadingLevel(p, _style.BaseSize);
        var quote = p is not null && EditorDocument.IsQuote(p);
        var codeBlock = p is not null && EditorDocument.IsCodeBlock(p);
        var list = p?.Parent is ListItem { List: { } l } ? l.MarkerStyle == TextMarkerStyle.Decimal ? 2 : 1 : 0;
        return
        [
            Item("正文", "Ctrl+Alt+0", () => SetHeading(0), check: level == 0 && !quote && !codeBlock && list == 0),
            Item("一级标题", "Ctrl+Alt+1", () => SetHeading(1), check: level == 1),
            Item("二级标题", "Ctrl+Alt+2", () => SetHeading(2), check: level == 2),
            Item("三级标题", "Ctrl+Alt+3", () => SetHeading(3), check: level == 3),
            new Separator(),
            Item("引用", "> 空格", ToggleQuote, check: quote),
            Item("代码块", "``` 空格", ToggleCodeBlock, check: codeBlock),
            Item("无序列表", "- 空格", () => ToggleList(TextMarkerStyle.Disc), check: list == 1),
            Item("有序列表", "1. 空格", () => ToggleList(TextMarkerStyle.Decimal), check: list == 2),
        ];
    }

    internal static MenuItem Item(string header, string gesture, Action action, bool enabled = true, bool check = false)
    {
        var item = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled, IsChecked = check };
        item.Click += (_, _) => action();
        return item;
    }
}
