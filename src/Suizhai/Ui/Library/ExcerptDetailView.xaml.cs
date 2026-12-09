using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using Suizhai.Library;

namespace Suizhai.Ui;

/// <summary>
/// 单条详情。字段都绑定到 DetailViewModel；这里只处理纯界面的部分：
/// 正文编辑器（排版视图）和源码框的切换、搜索命中高亮与跳转、右键菜单（拆成新摘录、粘贴图片）、"整理来源"和颜色菜单。
/// </summary>
public partial class ExcerptDetailView : UserControl
{
    MatchHighlightAdorner? _highlighter;
    DetailViewModel? _vm;

    /// <summary>当前的搜索词（排版视图和源码框都按它标出命中）。</summary>
    string _query = "";

    public ExcerptDetailView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null)
            {
                _vm.PropertyChanged -= OnVmChanged;
                _vm.FlushPendingEdits = null;
            }
            _vm = DataContext as DetailViewModel;
            if (_vm is not null)
            {
                _vm.PropertyChanged += OnVmChanged;
                _vm.FlushPendingEdits = RichBody.Flush;
            }
        };
        // 正文编辑器：[[ 引用补全、引用显示成被引用那条的开头、Ctrl+单击打开链接和引用
        RichBody.RefSearch = q => Vm?.SearchForReference(q) ?? [];
        RichBody.RefLabel = raw => Vm?.RefLabel(raw);
        RichBody.OpenLink = url => Vm?.OpenLink(url);
        RichBody.OpenRef = raw => Vm?.OpenRef(raw);
        RichBody.ExtendMenu = ExtendBodyMenu;
        RichBody.MatchesChanged += UpdateMatchBar;
        // 源码框、备注里打 [[ 弹出摘录列表，插入引用
        RefCompletion.Attach(BodyBox, q => Vm?.SearchForReference(q) ?? []);
        RefCompletion.Attach(NoteBox, q => Vm?.SearchForReference(q) ?? []);
    }

    DetailViewModel? Vm => _vm;
    TextBoxBase ActiveBody => SourceMode ? BodyBox : RichBody;
    bool _updatingProgress;
    bool _bilingualSplit;
    string? _ticksBody;
    string? _ticksQuery;
    double _ticksWidth;
    bool _ticksVisible;

    void OnDetailSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyBilingualLayout();
        UpdateBodyViewportHeight();
        RenderHitTicks();
    }

    void UpdateBodyViewportHeight()
    {
        // 长文按视口动态给足高度，避免小窗被写死或压扁
        var available = ReadingScroll.ActualHeight > 0 ? ReadingScroll.ActualHeight - 84 : 480;
        var cap = Math.Clamp(available, 260, 620);
        RichBody.MaxHeight = cap;
        BodyBox.MaxHeight = cap;
    }

    void ApplyBilingualLayout()
    {
        // 可用阅读宽度 >= 760 时才启用双栏，避免抽屉展开时把中文译文挤窄
        var hasTranslation = Vm is { HasTranslation: true };
        var canSplit = hasTranslation && ActualWidth >= 760;
        var split = _bilingualSplit && canSplit;

        TranslationJump.Content = canSplit ? "双栏对照" : "译文";
        TranslationJump.ToolTip = canSplit ? "宽屏左右齐平双栏对照查看原文与译文" : "滚动查看译文（加宽窗口或收起侧栏可并排对照）";
        SplitToggleLink.Visibility = canSplit ? Visibility.Visible : Visibility.Collapsed;

        ReaderContainer.MaxWidth = split ? 980 : 700;
        SplitGapColumn.Width = split ? new GridLength(24) : new GridLength(0);
        SplitRightColumn.Width = split ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(TranslationContainer, split ? 0 : 1);
        Grid.SetColumn(TranslationContainer, split ? 2 : 0);
        TranslationContainer.Margin = split ? new Thickness(0) : new Thickness(0, 18, 0, 0);
        SplitOriginalLabel.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        SplitTranslationLabel.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        TranslationSingleHeader.Visibility = split ? Visibility.Collapsed : Visibility.Visible;
        TranslationCard.Padding = split ? new Thickness(14, 0, 14, 8) : new Thickness(14, 10, 14, 10);
        TranslationCard.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        TranslationCard.BorderThickness = split ? new Thickness(2, 0, 0, 0) : new Thickness(1);
        if (split) TranslationCard.Background = System.Windows.Media.Brushes.Transparent;
        else TranslationCard.SetResourceReference(Border.BackgroundProperty, "CanvasBrush");
        TranslationCard.CornerRadius = split ? new CornerRadius(0) : new CornerRadius(11);

        // 抽屉展开导致宽度 < 760 自动回退单栏时，同步顶部高亮态，避免“双栏对照”高亮但实际单栏错位
        if (_bilingualSplit && hasTranslation)
            MarkReadingSection(split ? TranslationJump : BodyJump);
    }

    void OnToggleSplitClick(object sender, RoutedEventArgs e)
    {
        if (ActualWidth < 760) return;
        _bilingualSplit = !_bilingualSplit;
        ApplyBilingualLayout();
        MarkReadingSection(_bilingualSplit ? TranslationJump : BodyJump);
    }

    void OnCompactHeaderClick(object sender, MouseButtonEventArgs e)
    {
        ReadingScroll.ScrollToTop();
        ActiveBody.ScrollToHome();
        e.Handled = true;
    }

    void OnOpenOrganizeClick(object sender, RoutedEventArgs e) => ShowOrganization(OrganizePanel);

    void OnOpenOrganizeMouseUp(object sender, MouseButtonEventArgs e)
    {
        ShowOrganization(OrganizePanel);
        e.Handled = true;
    }

    void OnReadingScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        UpdateBodyViewportHeight();
        var body = ActiveBody;
        var range = body.ExtentHeight - body.ViewportHeight;
        var isLong = range > 8;
        var wasVisible = ReadingProgress.Visibility == Visibility.Visible;
        ReadingProgress.Visibility = isLong ? Visibility.Visible : Visibility.Collapsed;
        _updatingProgress = true;
        ReadingProgress.Value = isLong ? Math.Clamp(body.VerticalOffset / range, 0, 1) : 0;
        _updatingProgress = false;

        // 长文向下滚动时自动收起大标题为 1 行精简头，把垂直阅读空间还给正文
        var scrolledDeep = isLong && body.VerticalOffset > 40;
        FullHeader.Visibility = scrolledDeep ? Visibility.Collapsed : Visibility.Visible;
        CompactHeader.Visibility = scrolledDeep ? Visibility.Visible : Visibility.Collapsed;
        ReaderContainer.Margin = scrolledDeep ? new Thickness(36, 12, 36, 20) : new Thickness(36, 20, 36, 28);
        if (isLong != wasVisible) RenderHitTicks();
    }

    void OnSeekReading(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingProgress || ReadingProgress.Visibility != Visibility.Visible) return;
        var body = ActiveBody;
        var range = body.ExtentHeight - body.ViewportHeight;
        ReadingScroll.ScrollToTop();
        body.ScrollToVerticalOffset(e.NewValue * Math.Max(0, range));
        MarkReadingSection(BodyJump);
    }

    void OnJumpBody(object sender, RoutedEventArgs e)
    {
        _bilingualSplit = false;
        ApplyBilingualLayout();
        ReadingScroll.ScrollToTop();
        ActiveBody.ScrollToHome();
        MarkReadingSection(BodyJump);
    }

    void OnJumpTranslation(object sender, RoutedEventArgs e)
    {
        _bilingualSplit = ActualWidth >= 760;
        ApplyBilingualLayout();
        MarkReadingSection(TranslationJump);
        if (!_bilingualSplit)
            Dispatcher.BeginInvoke(() => TranslationContainer.BringIntoView(), DispatcherPriority.Loaded);
    }

    void OnJumpNote(object sender, RoutedEventArgs e)
    {
        NoteFrame.Tag = true;
        MarkReadingSection(NoteJump);
        Dispatcher.BeginInvoke(() =>
        {
            NoteFrame.BringIntoView();
            if (!NoteBox.IsReadOnly) NoteBox.Focus();
        }, DispatcherPriority.Loaded);
    }

    void MarkReadingSection(Button active)
    {
        BodyJump.Tag = active == BodyJump ? "active" : null;
        TranslationJump.Tag = active == TranslationJump ? "active" : null;
        NoteJump.Tag = active == NoteJump ? "active" : null;
    }

    /// <summary>在顶部发丝阅读进度轨上绘制高辨识度琥珀色搜索命中书签刻度，点击直接跳到对应位置。</summary>
    void RenderHitTicks()
    {
        var visible = ReadingProgress.Visibility == Visibility.Visible;
        var body = Vm?.Body ?? "";
        var width = HitTicksCanvas.ActualWidth;
        if (_ticksVisible == visible && _ticksQuery == _query && ReferenceEquals(_ticksBody, body) && Math.Abs(_ticksWidth - width) < 0.5)
            return;
        _ticksVisible = visible;
        _ticksQuery = _query;
        _ticksBody = body;
        _ticksWidth = width;

        HitTicksCanvas.Children.Clear();
        if (!visible || string.IsNullOrWhiteSpace(_query) || body.Length == 0 || width < 40)
            return;
        var terms = Core.Search.SearchQuery.SplitTerms(_query);
        if (terms.Count == 0) return;
        var offsets = new List<double>();
        foreach (var term in terms)
        {
            for (var idx = body.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                 idx >= 0 && offsets.Count < 40;
                 idx = body.IndexOf(term, idx + Math.Max(1, term.Length), StringComparison.OrdinalIgnoreCase))
            {
                offsets.Add(Math.Clamp((double)idx / body.Length, 0.015, 0.975));
            }
        }
        if (offsets.Count == 0) return;
        foreach (var ratio in offsets.Order().Distinct())
        {
            var tick = new Border
            {
                Width = 6, Height = 10, CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand, ToolTip = "点击跳转到此处搜索命中",
            };
            // 动态绑定画刷，切换深浅主题时自动更新颜色，无需手动重绘
            tick.SetResourceReference(Border.BackgroundProperty, "MarkerBrush");
            tick.SetResourceReference(Border.BorderBrushProperty, "PageBrush");
            var targetRatio = ratio;
            tick.MouseLeftButtonUp += (_, ev) =>
            {
                ReadingProgress.Value = targetRatio;
                ev.Handled = true;
            };
            Canvas.SetLeft(tick, Math.Clamp(ratio * width - 3, 2, width - 10));
            Canvas.SetTop(tick, 1);
            HitTicksCanvas.Children.Add(tick);
        }
    }

    void OnReaderWheel(object sender, MouseWheelEventArgs e)
    {
        TextBoxBase[] editors = [RichBody, BodyBox, TranslationBox, NoteBox];
        var editor = editors.FirstOrDefault(box => box.IsMouseOver);
        if (editor is null) return;
        if (e.Delta > 0 ? editor.VerticalOffset > 0 : editor.VerticalOffset + editor.ViewportHeight < editor.ExtentHeight - 0.5)
            return;
        ReadingScroll.ScrollToVerticalOffset(ReadingScroll.VerticalOffset - e.Delta / 3d);
        e.Handled = true;
    }

    void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DetailViewModel.HasTranslation))
            ApplyBilingualLayout();
        if (e.PropertyName != nameof(DetailViewModel.IsSourceMode)) return;
        // 换了显示方式：在新显示的那个上面标出搜索命中
        Dispatcher.BeginInvoke(() => SetHighlight(_query, jumpToFirst: false), DispatcherPriority.Loaded);
    }

    void OnSourceToggleClick(object sender, RoutedEventArgs e)
    {
        Vm?.ToggleSourceModeCommand.Execute(null);
        FocusBody();
    }

    /// <summary>正文里按 Ctrl+V：剪贴板里只有图片（没有文字）时，把图片加到这条摘录上。</summary>
    void OnBodyKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && TryPasteImage()) e.Handled = true;
    }

    // ---------- 右键菜单 ----------

    /// <summary>排版视图的右键菜单：编辑器自己的格式菜单后面，加上粘贴图片、拆成新摘录、查看源码。</summary>
    void ExtendBodyMenu(ContextMenu menu)
    {
        if (Vm is not { } vm) return;
        if (vm.IsEditable)
        {
            bool hasImage;
            try { hasImage = Clipboard.ContainsImage(); }
            catch (System.Runtime.InteropServices.COMException) { hasImage = false; }
            menu.Items.Add(Editor.MarkupEditor.Item("粘贴图片", "", OnPasteImageCore, hasImage));
            menu.Items.Add(new Separator());
            var canSplit = vm is { CanActOnSaved: true } && !RichBody.Selection.IsEmpty && RichBody.Selection.Text.Trim().Length > 0;
            menu.Items.Add(Editor.MarkupEditor.Item("把选中的文字拆成新摘录", "", SplitRichSelection, canSplit));
        }
        menu.Items.Add(Editor.MarkupEditor.Item("查看源码", "", () =>
        {
            vm.ToggleSourceModeCommand.Execute(null);
            FocusBody();
        }));
    }

    void SplitRichSelection()
    {
        if (Vm is not { } vm) return;
        if (RichBody.SplitSelection() is { } split) vm.SplitSelection(split.Remaining, split.Piece);
        else vm.SetStatus("选中的是空白或者全部正文，没有可以拆出来的部分。", error: true);
    }

    void OnBodyMenuOpened(object sender, RoutedEventArgs e)
    {
        try { PasteImageItem.IsEnabled = Clipboard.ContainsImage(); }
        catch (System.Runtime.InteropServices.COMException) { PasteImageItem.IsEnabled = false; }
        SplitMenuItem.IsEnabled = Vm is { CanActOnSaved: true, IsEditable: true } && BodyBox.SelectionLength > 0 && BodyBox.SelectedText.Trim().Length > 0
                                  && BodyBox.SelectionLength < BodyBox.Text.Length;
    }

    void OnBoldClick(object sender, RoutedEventArgs e) => MarkupEditing.Toggle(BodyBox, "**");

    void OnMarkClick(object sender, RoutedEventArgs e) => MarkupEditing.Toggle(BodyBox, "==");

    /// <summary>剪贴板里有图片（且没有文字）就加到这条摘录上。返回是否加了。</summary>
    bool TryPasteImage(bool evenWithText = false)
    {
        if (Vm is not { IsEditable: true } vm) return false;
        try { if (!evenWithText && Clipboard.ContainsText()) return false; }
        catch (System.Runtime.InteropServices.COMException) { return false; }
        if (ImageHelper.ClipboardImage() is not { } image) return false;
        try { vm.AddImage(ImageHelper.Save(App.Current.Services.Attachments, image)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            vm.SetStatus($"保存图片失败：{ex.Message}", error: true);
        }
        return true;
    }

    void OnPasteImage(object sender, RoutedEventArgs e) => OnPasteImageCore();

    void OnPasteImageCore()
    {
        if (!TryPasteImage(evenWithText: true)) Vm?.SetStatus("剪贴板里没有图片。", error: true);
    }

    /// <summary>源码框右键菜单"插入摘录引用"：在光标处打上 [[，弹出摘录列表。</summary>
    void OnInsertRef(object sender, RoutedEventArgs e)
    {
        BodyBox.Focus();
        BodyBox.SelectedText = "[[";
        BodyBox.CaretIndex = BodyBox.SelectionStart + 2;
        BodyBox.SelectionLength = 0;
    }

    void OnRemoveImage(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ImageItem image }) Vm?.RemoveImageCommand.Execute(image);
    }

    void OnSplitClick(object sender, RoutedEventArgs e) => Vm?.SplitSelection(BodyBox.SelectionStart, BodyBox.SelectionLength);

    // ---------- 搜索命中 ----------

    bool SourceMode => Vm is { IsSourceMode: true };
    long? _readingId;

    /// <summary>按搜索词标出正文里的命中。jumpToFirst：第一处不在视野里时滚过去。</summary>
    public void SetHighlight(string query, bool jumpToFirst)
    {
        if (_readingId != Vm?.CurrentId)
        {
            _readingId = Vm?.CurrentId;
            _bilingualSplit = false;
            TranslationContainer.Tag = null;
            ApplyBilingualLayout();
            NoteFrame.Tag = null;
            MarkReadingSection(BodyJump);
            ReadingScroll.ScrollToTop();
        }
        _query = query;
        if (SourceMode) ApplySourceHighlight(jumpToFirst);
        else
        {
            RichBody.SetHighlight(query);
            if (jumpToFirst) RichBody.RevealFirstMatch();
        }
        UpdateMatchBar();
        RenderHitTicks();
    }

    void ApplySourceHighlight(bool jumpToFirst)
    {
        if (_highlighter is null)
        {
            // 这个控件一直折叠着的话，内容还没接进窗口的可视树，找不到装饰层：刚显示时先排一次版
            if (BodyBox.IsVisible && AdornerLayer.GetAdornerLayer(BodyBox) is null) UpdateLayout();
            _highlighter = MatchHighlightAdorner.Attach(BodyBox);
            if (_highlighter is null) return;
            _highlighter.MatchesChanged += UpdateMatchBar;
        }
        _highlighter.SetQuery(_query);
        if (jumpToFirst && _highlighter.Count > 0)
        {
            // 等正文排好版再判断第一处是否可见
            Dispatcher.BeginInvoke(() =>
            {
                if (_highlighter is not { Count: > 0, Current: < 0 } h || !BodyBox.IsVisible) return;
                BodyBox.UpdateLayout();
                var idx = SearchTermsFirstIndex(BodyBox.Text, _query);
                var last = BodyBox.GetLastVisibleLineIndex();
                if (idx >= 0 && last > 0 && BodyBox.GetLineIndexFromCharacterIndex(idx) >= last) h.Go(1);
            }, DispatcherPriority.Background);
        }
    }

    static int SearchTermsFirstIndex(string text, string query) =>
        Core.Search.SearchQuery.SplitTerms(query)
            .Select(t => text.IndexOf(t, StringComparison.OrdinalIgnoreCase))
            .Where(i => i >= 0).DefaultIfEmpty(-1).Min();

    /// <summary>跳到下一处（1）或上一处（-1）命中。详情没显示或没有命中时返回 false。</summary>
    public bool GoMatch(int delta)
    {
        if (Visibility != Visibility.Visible) return false;
        var moved = SourceMode ? _highlighter is not null && _highlighter.Go(delta) : RichBody.GoMatch(delta);
        if (moved)
        {
            FrameworkElement editor = SourceMode ? BodyBox : RichBody;
            var match = SourceMode ? BodyBox.GetRectFromCharacterIndex(BodyBox.CaretIndex)
                                   : RichBody.CaretPosition.GetCharacterRect(LogicalDirection.Forward);
            if (!match.IsEmpty) editor.BringIntoView(match);
        }
        UpdateMatchBar();
        return moved;
    }

    void UpdateMatchBar()
    {
        var (count, current) = SourceMode ? (_highlighter?.Count ?? 0, _highlighter?.Current ?? -1) : (RichBody.MatchCount, RichBody.MatchCurrent);
        if (count == 0 || Visibility != Visibility.Visible)
        {
            MatchBar.Visibility = Visibility.Collapsed;
            return;
        }
        MatchBar.Visibility = Visibility.Visible;
        MatchText.Text = current >= 0 ? $"命中 {current + 1} / {count}" : $"正文命中 {count} 处";
        RenderHitTicks();
    }

#if DEBUG || PERF
    /// <summary>性能回归：在正文末尾打一个字（和真实按键一样触发写回）。</summary>
    internal (long CommitMs, bool Deferred) PerfType()
    {
        var deferred = RichBody.IsDeferred;
        var end = RichBody.Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
        end.InsertTextInRun("字");
        return (RichBody.LastCommitMs, deferred);
    }

    /// <summary>性能回归：立即写回一次，返回耗时（毫秒）和是否已改成停顿后再写回。</summary>
    internal (long Ms, bool Deferred) PerfCommit()
    {
        RichBody.CommitNow();
        return (RichBody.LastCommitMs, RichBody.IsDeferred);
    }
#endif

    public void FocusBody() => Dispatcher.BeginInvoke(() =>
    {
        if (SourceMode) BodyBox.Focus();
        else RichBody.Focus();
    }, DispatcherPriority.Loaded);

    /// <summary>点亮星标时轻轻放大一下。</summary>
    public void PopStar() => Animations.Pop(StarButton);

    void OnNextMatch(object sender, RoutedEventArgs e) => GoMatch(1);

    void OnPrevMatch(object sender, RoutedEventArgs e) => GoMatch(-1);

    void OnDetailsMenu(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || Window.GetWindow(this)?.DataContext is not LibraryViewModel library) return;
        var items = new List<MenuEntry>
        {
            new(library.IsFocusMode ? "退出专注阅读（F11）" : "专注阅读（F11）",
                () => library.ToggleFocusModeCommand.Execute(null)),
            new(vm.Body.Length > DetailViewModel.RichEditLimit ? "正文太长，正在使用源码编辑" : vm.IsSourceMode ? "回到排版视图" : "查看源码",
                () => OnSourceToggleClick(sender, e), IsEnabled: vm.Body.Length <= DetailViewModel.RichEditLimit),
            new("复制原文", () => vm.CopyBodyCommand.Execute(null), SeparatorBefore: true),
            new("复制为 Markdown", () => vm.CopyMarkdownCommand.Execute(null), IsEnabled: vm.CanActOnSaved && vm.IsEditable)
        };
        if (vm.CanOpenUrl)
        {
            items.Add(new("在浏览器中打开网页", () => vm.OpenUrlCommand.Execute(null)));
            items.Add(new("复制段落链接", () => vm.CopyParagraphLinkCommand.Execute(null)));
        }
        if (vm.ShowSourceLink)
            items.Add(new(vm.SourceLinkText, () => vm.OpenSourceCommand.Execute(null)));
        if (vm.IsEditable || vm.CanActOnSaved)
            items.Add(new("分类、标签与关联", () => ShowOrganization(OrganizePanel)));
        if (vm.IsEditable)
        {
            items.Add(new(vm.TranslateActionLabel, () => vm.GenerateTranslationCommand.Execute(null)));
            if (!vm.HasTranslation)
                items.Add(new("手动添加译文", OpenManualTranslation));
            items.Add(new("编辑网页链接", () => ShowOrganization(SourceUrlBox)));
        }
        if (vm.CanActOnSaved && vm.IsEditable)
        {
            items.Add(new(vm.ColorTip, () => { }, SeparatorBefore: true, Children: vm.ColorMenu()));
            items.Add(new(vm.InReview ? "移出回顾" : "加入回顾", () => vm.ToggleReviewCommand.Execute(null)));
            if (vm.ShowSourceActions) items.Add(new("整理来源", () => { }, Children: vm.SourceMenu()));
            items.Add(new("移到回收站（Delete）", () => vm.DeleteCommand.Execute(null), SeparatorBefore: true));
        }
        LibraryMenus.Show(items, (FrameworkElement)sender);
    }

    void OpenManualTranslation()
    {
        TranslationContainer.Tag = true;
        ApplyBilingualLayout();
        Dispatcher.BeginInvoke(() =>
        {
            TranslationContainer.BringIntoView();
            if (!TranslationBox.IsReadOnly) TranslationBox.Focus();
        }, DispatcherPriority.Loaded);
    }

    void ShowOrganization(FrameworkElement target)
    {
        OrganizePanel.SetCurrentValue(Expander.IsExpandedProperty, true);
        Dispatcher.BeginInvoke(() =>
        {
            target.BringIntoView();
            target.Focus();
        }, DispatcherPriority.Loaded);
    }
}
