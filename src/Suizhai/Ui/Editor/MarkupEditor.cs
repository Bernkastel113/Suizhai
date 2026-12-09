using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using Suizhai.Core.Markup;

namespace Suizhai.Ui.Editor;

/// <summary>
/// 摘录正文的所见即所得编辑器：直接改排好版的文字。内容（<see cref="Markdown"/>）仍是纯文本 + Markdown 子集，
/// 打开时解析成段落，每次改动后写回；没改动的段落照抄原文（见 <see cref="MarkdownWriter.Compose"/>）。
/// 快捷键：Ctrl+B 加粗、Ctrl+I 斜体、Ctrl+Shift+X 删除线、Ctrl+H 划重点、Ctrl+K 插入链接、
/// Ctrl+Alt+1~3 标题、Ctrl+Alt+0 正文、Ctrl+Shift+V 粘贴纯文本。输入 "- "、"&gt; "、"# "、"**字**" 等会自动变成对应格式。
/// </summary>
public sealed partial class MarkupEditor : RichTextBox
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(MarkupEditor),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnMarkdownChanged)
        {
            DefaultUpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged,
        });

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
        nameof(Placeholder), typeof(string), typeof(MarkupEditor), new PropertyMetadata("", (d, _) => ((MarkupEditor)d)._placeholder?.InvalidateVisual()));

    /// <summary>正文（Markdown 子集）。</summary>
    public string Markdown
    {
        get => (string)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    /// <summary>[[ 补全：按搜索词找摘录，返回（编号, 开头）。没设就不弹补全。</summary>
    public Func<string, IReadOnlyList<(long Id, string Preview)>>? RefSearch { get; set; }

    /// <summary>[[#编号]] 显示成什么；返回 null 时显示原文。</summary>
    public Func<string, string?>? RefLabel { get; set; }

    /// <summary>Ctrl+单击链接。</summary>
    public Action<string>? OpenLink { get; set; }

    /// <summary>Ctrl+单击摘录引用，参数是括号里的原文。</summary>
    public Action<string>? OpenRef { get; set; }

    /// <summary>正文字号；不设时跟随"设置 → 外观"里的阅读字号（快速搜索的预览用小一点的固定字号）。</summary>
    public double? DocumentFontSize { get; set; }

    /// <summary>正文四周的留白。</summary>
    public Thickness DocumentPagePadding { get; set; } = new(12, 10, 12, 10);

    /// <summary>右键菜单打开前，让使用的地方加上自己的菜单项（例如"拆成新摘录"）。</summary>
    public Action<ContextMenu>? ExtendMenu { get; set; }

    /// <summary>链接地址输入框的父窗口（插入链接时用）。</summary>
    Window? OwnerWindow => Window.GetWindow(this);

    /// <summary>最近一次读入或写出的正文：绑定把它送回来时不用重新排版。</summary>
    string _written = "";

    /// <summary>读入时的原文：写回时没改动的段落照抄它。</summary>
    string _original = "";

    /// <summary>解析好的原文（第一次写回时才解析，之后反复用）。</summary>
    MarkdownWriter.Baseline? _baseline;

    MarkdownWriter.Baseline Baseline => _baseline ??= new MarkdownWriter.Baseline(_original);

    bool _loading;
    EditorStyle _style;
    readonly DispatcherTimer _deferTimer;

    /// <summary>正文很长、写回一次超过 20 毫秒时，改为停止输入一会儿再写回（失去焦点、Flush 时立即写）。</summary>
    bool _deferred;

    PlaceholderAdorner? _placeholder;
    AdornerLayer? _adornerLayer;
    Window? _attachedWindow;
    ScrollViewer? _outerScroll;
    internal RichMatchHighlighter? Highlighter { get; private set; }

    public MarkupEditor()
    {
        AcceptsReturn = true;
        AcceptsTab = false;
        IsDocumentEnabled = false;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        IsInactiveSelectionHighlightEnabled = true;
        SpellCheck.SetIsEnabled(this, false);
        _style = new EditorStyle(16, System.Windows.Media.Brushes.Khaki, System.Windows.Media.Brushes.SeaGreen, System.Windows.Media.Brushes.Gray,
            EditorStyle.DefaultCodeFont);
        _deferTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(300) };
        _deferTimer.Tick += (_, _) => Flush();

        Document = NewDocument();
        DisableUnsupportedCommands();
        DataObject.AddCopyingHandler(this, OnCopying);
        DataObject.AddPastingHandler(this, OnPasting);
        TextChanged += OnTextChanged;
        AddHandler(TextInputEvent, new TextCompositionEventHandler(OnTextInputDone), handledEventsToo: true);
        SelectionChanged += (_, _) => OnSelectionMoved();
        LostKeyboardFocus += (_, _) => { Flush(); HideToolbar(); };
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnEditorScrollChanged));
        ContextMenu = new ContextMenu();
        ContextMenuOpening += OnContextMenuOpening;

        Loaded += (_, _) =>
        {
            ThemeService.Changed -= OnStyleChanged;
            ThemeService.ReadingChanged -= OnStyleChanged;
            ThemeService.Changed += OnStyleChanged;
            ThemeService.ReadingChanged += OnStyleChanged;
            AttachHostEvents();
            var style = EditorStyle.FromResources(this, DocumentFontSize);
            if (style != _style)
            {
                _style = style;
                Reload(Markdown, keepOriginal: true);
            }
            AttachAdorners();
        };
        Unloaded += (_, _) =>
        {
            Flush();
            _deferTimer.Stop();
            ThemeService.Changed -= OnStyleChanged;
            ThemeService.ReadingChanged -= OnStyleChanged;
            DetachHostEvents();
            HideToolbar();
            CloseRefPopup();
        };
        InitRefCompletion();
        // 空正文也要有一个段落放光标
        Reload("", keepOriginal: false);
    }

    /// <summary>搜索命中的数量或当前项变了。</summary>
    public event Action? MatchesChanged;

    void AttachHostEvents()
    {
        var window = OwnerWindow;
        if (window != _attachedWindow)
        {
            if (_attachedWindow is not null)
            {
                _attachedWindow.LocationChanged -= OnHostWindowChanged;
                _attachedWindow.Deactivated -= OnHostWindowChanged;
            }
            _attachedWindow = window;
            if (window is not null)
            {
                window.LocationChanged += OnHostWindowChanged;
                window.Deactivated += OnHostWindowChanged;
            }
        }
        var outer = FindOuterScrollViewer();
        if (outer != _outerScroll)
        {
            if (_outerScroll is not null) _outerScroll.ScrollChanged -= OnEditorScrollChanged;
            _outerScroll = outer;
            if (outer is not null) outer.ScrollChanged += OnEditorScrollChanged;
        }
    }

    void DetachHostEvents()
    {
        if (_attachedWindow is not null)
        {
            _attachedWindow.LocationChanged -= OnHostWindowChanged;
            _attachedWindow.Deactivated -= OnHostWindowChanged;
            _attachedWindow = null;
        }
        if (_outerScroll is not null)
        {
            _outerScroll.ScrollChanged -= OnEditorScrollChanged;
            _outerScroll = null;
        }
    }

    ScrollViewer? FindOuterScrollViewer()
    {
        for (var cur = System.Windows.Media.VisualTreeHelper.GetParent(this); cur is not null; cur = System.Windows.Media.VisualTreeHelper.GetParent(cur))
            if (cur is ScrollViewer sv) return sv;
        return null;
    }

    void OnHostWindowChanged(object? sender, EventArgs e)
    {
        HideToolbar();
        CloseRefPopup();
    }

    void OnEditorScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0 || e.HorizontalChange != 0)
        {
            HideToolbar();
            CloseRefPopup();
        }
    }

    FlowDocument NewDocument()
    {
        var doc = new FlowDocument { PagePadding = DocumentPagePadding, TextAlignment = TextAlignment.Left };
        doc.SetResourceReference(FlowDocument.FontFamilyProperty, "ReadingFont");
        if (DocumentFontSize is { } size)
        {
            doc.FontSize = size;
            doc.LineHeight = Math.Round(size * 1.65);
        }
        else
        {
            doc.SetResourceReference(FlowDocument.FontSizeProperty, "ReadingFontSize");
            doc.SetResourceReference(FlowDocument.LineHeightProperty, "ReadingLineHeight");
        }
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "InkBrush");
        return doc;
    }

    void OnStyleChanged()
    {
        // 换主题、改阅读字号：颜色和标题字号都是排版时取的，整篇重排
        Dispatcher.BeginInvoke(() =>
        {
            AttachAdorners();
            var style = EditorStyle.FromResources(this, DocumentFontSize);
            if (style == _style) return;
            Flush();
            _style = style;
            Reload(Markdown, keepOriginal: true);
        }, DispatcherPriority.Background);
    }

    void AttachAdorners()
    {
        var layer = AdornerLayer.GetAdornerLayer(this);
        if (layer is null || layer == _adornerLayer) return;
        if (Highlighter is { } attached)
        {
            _adornerLayer!.Remove(_placeholder!);
            _adornerLayer.Remove(attached);
        }
        else
        {
            _placeholder = new PlaceholderAdorner(this);
            Highlighter = new RichMatchHighlighter(this);
            Highlighter.MatchesChanged += () => MatchesChanged?.Invoke();
            Highlighter.SetQuery(_highlightQuery);
        }
        _adornerLayer = layer;
        layer.Add(_placeholder!);
        layer.Add(Highlighter);
        if (_revealMatchOnLoad) Highlighter.RevealFirstIfHidden();
        _revealMatchOnLoad = false;
    }

    // ---------- 读入 ----------

    static void OnMarkdownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var editor = (MarkupEditor)d;
        var text = e.NewValue as string ?? "";
        if (text == editor._written) return;
        editor.Reload(text, keepOriginal: false);
    }

    /// <summary>重新排版。keepOriginal：保留原来的对照原文（只是换了样式）。</summary>
    void Reload(string text, bool keepOriginal)
    {
        _deferTimer.Stop();
        _loading = true;
        try
        {
            var caret = IsKeyboardFocusWithin ? Document.ContentStart.GetOffsetToPosition(CaretPosition) : -1;
            if (!keepOriginal)
            {
                _original = text;
                _baseline = null;
            }
            _written = text;
            var doc = NewDocument();
            foreach (var block in EditorDocument.Build(LiteMarkdown.Parse(text), _style, RefLabel)) doc.Blocks.Add(block);
            Document = doc;
            if (caret >= 0 && keepOriginal && doc.ContentStart.GetPositionAtOffset(caret) is { } p) CaretPosition = p;
        }
        finally
        {
            _loading = false;
        }
        _placeholder?.InvalidateVisual();
        if (Highlighter is { } highlighter)
        {
            highlighter.Recompute(keepCurrent: false);
            Dispatcher.BeginInvoke(highlighter.InvalidateVisual, DispatcherPriority.Loaded);
        }
    }

    // ---------- 写回 ----------

    void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        _placeholder?.InvalidateVisual();
        CheckTypedShortcut();
        if (_deferred)
        {
            _deferTimer.Stop();
            _deferTimer.Start();
        }
        else Commit();
    }

    /// <summary>最近一次写回（读出内容 + 写成 Markdown）用了多少毫秒（性能回归用）。</summary>
    internal long LastCommitMs { get; private set; }

    /// <summary>正文太长、已经改成停顿后再写回。</summary>
    internal bool IsDeferred => _deferred;

    /// <summary>不管有没有修改，立即写回一次（性能回归量写回的耗时）。</summary>
    internal void CommitNow()
    {
        _deferTimer.Stop();
        Commit();
    }

    /// <summary>有还没写回的修改就立即写回（保存前调用）。</summary>
    public void Flush()
    {
        if (!_deferTimer.IsEnabled) return;
        _deferTimer.Stop();
        Commit();
    }

    void Commit()
    {
        var watch = Stopwatch.StartNew();
        var text = MarkdownWriter.Compose(EditorDocument.Read(Document, _style.BaseSize, EditorDocument.Range.All), Baseline);
        LastCommitMs = watch.ElapsedMilliseconds;
        _deferred = LastCommitMs > 20;
        if (text == _written) return;
        _written = text;
        SetCurrentValue(MarkdownProperty, text);
    }

    // ---------- 选中的内容 ----------

    /// <summary>选中的部分写成 Markdown（复制、快速搜索里"只用选中的部分"用）。没有选中返回空字符串。</summary>
    public string SelectedMarkdown =>
        Selection.IsEmpty ? "" : MarkdownWriter.Write(EditorDocument.Read(Document, _style.BaseSize, new EditorDocument.Range(Selection.Start, Selection.End, false)));

    /// <summary>选中了多少字（不含格式）。</summary>
    public int SelectedLength => Selection.IsEmpty ? 0 : Selection.Text.Replace("\r\n", "\n").Length;

    /// <summary>把选中的部分拆出来：返回（剩下的正文, 拆出的正文）。没有选中、选中的是空白或全部时返回 null。</summary>
    public (string Remaining, string Piece)? SplitSelection()
    {
        if (Selection.IsEmpty) return null;
        Flush();
        var range = new EditorDocument.Range(Selection.Start, Selection.End, false);
        var piece = MarkdownWriter.Write(EditorDocument.Read(Document, _style.BaseSize, range));
        var rest = MarkdownWriter.Compose(EditorDocument.Read(Document, _style.BaseSize, range with { Exclude = true }), Baseline);
        return piece.Trim().Length == 0 || rest.Trim().Length == 0 ? null : (rest, piece);
    }

    /// <summary>正文是空的（只有一个空段落）。</summary>
    /// <remarks>每次重画空白提示都会问，所以看到第一个字就停，不取整篇文字。</remarks>
    internal bool IsEmpty => Document.Blocks.Count switch
    {
        0 => true,
        1 => Document.Blocks.FirstBlock is Paragraph p && !HasText(p.Inlines),
        _ => false,
    };

    static bool HasText(InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            if (inline is Run run && !string.IsNullOrWhiteSpace(run.Text) || inline is Hyperlink) return true;
            if (inline is Span span && HasText(span.Inlines)) return true;
        }
        return false;
    }


    // ---------- 光标、搜索 ----------

    public void FocusStart()
    {
        Focus();
        CaretPosition = Document.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
        ScrollToHome();
    }

    public void FocusEnd()
    {
        Focus();
        CaretPosition = Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
    }

    /// <summary>在光标处插入纯文字（不解析标记）。</summary>
    public void InsertPlainText(string text)
    {
        Focus();
        InsertBlocks(PlainBlocks(text));
    }

    string _highlightQuery = "";
    bool _revealMatchOnLoad;

    /// <summary>按搜索词标出正文里的命中。</summary>
    public void SetHighlight(string query)
    {
        _highlightQuery = query;
        Highlighter?.SetQuery(query);
    }

    public int MatchCount => Highlighter?.Count ?? 0;
    public int MatchCurrent => Highlighter?.Current ?? -1;
    public bool GoMatch(int delta) => Highlighter is not null && Highlighter.Go(delta);

    /// <summary>第一处命中不在眼前时滚过去。</summary>
    public void RevealFirstMatch()
    {
        if (Highlighter is { } highlighter) highlighter.RevealFirstIfHidden();
        else _revealMatchOnLoad = true;
    }
}
