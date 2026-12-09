using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Suizhai.Core;
using Suizhai.Core.Export;
using Suizhai.Core.Search;
using Suizhai.Core.Storage;

namespace Suizhai.Library;

public sealed partial class LibraryViewModel
{
    // ---------- 筛选、排序、分组 ----------

    [ObservableProperty] IReadOnlyList<FilterChip> _filterChips = [];
    [ObservableProperty] bool _canSaveView;
    [ObservableProperty] bool _isGrouped;

    public ExcerptSort Sort
    {
        get => Enum.TryParse<ExcerptSort>(Services.Settings.LibrarySort, out var s) ? s : ExcerptSort.Default;
        set
        {
            if (Sort == value) return;
            Services.Settings.LibrarySort = value.ToString();
            Ui.SaveSettings();
            OnPropertyChanged();
            RefreshList();
        }
    }

    public bool GroupByDate
    {
        get => Services.Settings.LibraryGroupByDate;
        set
        {
            if (GroupByDate == value) return;
            Services.Settings.LibraryGroupByDate = value;
            Ui.SaveSettings();
            OnPropertyChanged();
            RefreshList();
        }
    }

    public IReadOnlyList<MenuEntry> SortMenu()
    {
        var current = Sort;
        var timeSort = current is ExcerptSort.Default or ExcerptSort.Created or ExcerptSort.Updated;
        MenuEntry Item(string text, ExcerptSort sort) => new(text, () => Sort = sort, IsChecked: current == sort);
        return
        [
            Item("默认（保存时间，新的在前）", ExcerptSort.Default),
            Item("修改时间", ExcerptSort.Updated),
            Item("来源（同一篇排在一起）", ExcerptSort.Source),
            Item("字数（长的在前）", ExcerptSort.Length),
            new("按日期分组（今天、昨天、本周…）", () => GroupByDate = !GroupByDate, SeparatorBefore: true, IsChecked: GroupByDate, IsEnabled: timeSort),
        ];
    }

    [RelayCommand]
    void SelectQuickNav(string? target)
    {
        if (target == "Sources")
        {
            TrySelectNav(SourceIndexItem);
            return;
        }
        var kind = target switch
        {
            "Starred" => NavKind.Starred,
            "Review" => NavKind.Review,
            "Overview" => NavKind.Overview,
            _ => NavKind.All,
        };
        if (NavItems.FirstOrDefault(n => n.Kind == kind) is { } nav) TrySelectNav(nav);
    }

    public void OpenOverview()
    {
        if (NavItems.FirstOrDefault(n => n.Kind == NavKind.Overview) is { } nav) TrySelectNav(nav);
    }

    [RelayCommand]
    void QuickToggleStar(ExcerptItem? item)
    {
        if (item is null || CurrentNav?.Kind == NavKind.Trash) return;
        var next = !item.Starred;
        try { Services.Excerpts.SetStarredMany([item.Id], next); }
        catch (Exception ex)
        {
            Ui.Inform("随摘", $"操作失败：{ex.Message}", DialogIcon.Warning);
            return;
        }
        if (Detail.CurrentId == item.Id && !Detail.IsNew) Detail.IsStarred = next;
        if (Services.Excerpts.Summary(item.Id) is { } latest) item.Update(latest);
        if (CurrentNav?.Kind == NavKind.Starred && !next) RefreshList();
        Services.NotifyDataChanged();
        ShowToast(next ? "已加星标收藏" : "已取消星标", canUndo: false);
    }

    [RelayCommand]
    void QuickCopyBody(ExcerptItem? item)
    {
        if (item is null || Services.Excerpts.Get(item.Id) is not { } excerpt) return;
        if (Ui.SetClipboard(excerpt.Body))
            ShowToast("已复制摘录正文", canUndo: false);
        else
            ShowToast("剪贴板暂时被占用，请重试", canUndo: false);
    }

    [RelayCommand]
    void QuickAddToMaterialList(ExcerptItem? item)
    {
        if (item is null || CurrentNav?.Kind == NavKind.Trash) return;
        RequestMaterialLists([item.Id]);
    }

    [RelayCommand]
    void RemoveFilterChip(FilterChip? chip)
    {
        if (chip is null) return;
        SetSearch(SearchSyntax.Remove(SearchText, chip.Token));
        RefreshList();
    }

    public void AddFilter(string condition)
    {
        SetSearch(SearchSyntax.Append(SearchText, condition));
        RefreshList();
        FocusSearchRequested?.Invoke();
    }

    static string Condition(string key, string value) => value.Any(char.IsWhiteSpace) || value.Contains('"')
        ? $"{key}:\"{value.Replace("\"", "")}\"" : $"{key}:{value}";

    public IReadOnlyList<MenuEntry> FilterMenu()
    {
        var tags = Services.Excerpts.TagCounts().Take(20).Select(t => new MenuEntry($"{t.Name}（{t.Count}）", () => AddFilter(Condition("tag", t.Name)))).ToList();
        var categories = _categories.Select(c => new MenuEntry(c.DisplayName, () => AddFilter(Condition("in", c.Name)))).ToList();
        return
        [
            new("带星标", () => AddFilter("is:star")),
            new("双语对照", () => AddFilter("is:bilingual")),
            new("有备注", () => AddFilter("has:note")),
            new("有链接", () => AddFilter("has:link")),
            new("没有标签", () => AddFilter("-has:tag")),
            new("保存时间", () => { }, SeparatorBefore: true, Children:
            [
                new("今天", () => AddFilter("after:今天")),
                new("最近 7 天", () => AddFilter("after:7天")),
                new("本月", () => AddFilter("after:本月")),
                new("今年", () => AddFilter("after:今年")),
                new("一年以前", () => AddFilter($"before:{DateTime.Today.AddYears(-1):yyyy-MM-dd}")),
            ]),
            new("标签", () => { }, Children: tags.Count > 0 ? tags : [new MenuEntry("还没有标签", () => { }, IsEnabled: false)]),
            new("分类", () => { }, Children: categories),
            new("搜索写法说明…", ShowSearchHelp, SeparatorBefore: true),
        ];
    }

    void ShowSearchHelp() => Ui.Inform("搜索写法", """
        缓存 击穿            同时包含这两个词
        "逻辑过期"            完整短语（可以包含空格）
        -广告                不包含"广告"
        tag:读书             带"读书"标签（也可以写 标签:读书）
        in:技术              在"技术"分类，包括它的子分类（也可以写 分类:技术）
        from:知乎            来源的标题、网址或程序名包含"知乎"（也可以写 来源:知乎）
        is:star / is:bilingual   带星标 / 双语对照
        has:note / has:link / has:tag / has:translation   有备注 / 有链接 / 有标签 / 有译文
        after:2026-01        2026 年 1 月 1 日以后保存的
        before:2026-06-15    2026 年 6 月 15 日以前保存的
        after:本月 / after:7天          也可以写今天、昨天、本周、上周、本月、上月、今年、去年

        条件前面加减号表示排除，例如 -tag:待办。常用的搜索可以点"保存为智能视图"，放到侧栏里。
        """, DialogIcon.Information);

    // ---------- 拖放 ----------

    public const string ExcerptDragFormat = "Suizhai.ExcerptIds";

    public IReadOnlyList<long> DragIds(long dragged) =>
        CurrentNav?.Kind == NavKind.Trash ? [] : SelectedIds.Contains(dragged) ? SelectedIds : [dragged];

    public static bool CanDropExcerpts(NavItem target) =>
        target.Kind is NavKind.Category or NavKind.Tag or NavKind.Starred or NavKind.Trash or NavKind.Review;

    public void DropExcerpts(IReadOnlyList<long> ids, NavItem target)
    {
        if (ids.Count == 0 || !CanDropExcerpts(target) || !ConfirmDiscardChanges()) return;
        if (target.Kind == NavKind.Review)
        {
            AddToReview(ids);
            return;
        }
        var list = ids.ToList();
        var before = list.Select(Services.Excerpts.Get).OfType<Excerpt>().ToList();
        string message;
        Action undo;
        try
        {
            switch (target.Kind)
            {
                case NavKind.Category:
                    var n = Services.Excerpts.MoveMany(list, target.Id!.Value);
                    message = $"已把 {n} 条移到「{target.Name}」";
                    var old = before.GroupBy(e => e.CategoryId).ToDictionary(g => g.Key, g => g.Select(e => e.Id).ToList());
                    undo = () => { foreach (var (cat, members) in old) Services.Excerpts.MoveMany(members, cat); };
                    break;
                case NavKind.Tag:
                    var added = before.Where(e => !e.Tags.Contains(target.Name, StringComparer.OrdinalIgnoreCase))
                        .ToDictionary(e => e.Id, IReadOnlyList<string> (_) => [target.Name]);
                    Services.Excerpts.AddTagsMany(list, [target.Name]);
                    message = $"已给 {list.Count} 条加上标签「{target.Name}」";
                    undo = () => Services.Excerpts.RemoveTagsMany(added);
                    break;
                case NavKind.Starred:
                    var unstarred = before.Where(e => !e.IsStarred).Select(e => e.Id).ToList();
                    Services.Excerpts.SetStarredMany(list, true);
                    message = $"已给 {list.Count} 条加上星标";
                    undo = () => Services.Excerpts.SetStarredMany(unstarred, false);
                    break;
                default:
                    Services.Excerpts.MoveToTrashMany(list);
                    message = $"已把 {list.Count} 条移到回收站";
                    undo = () => Services.Excerpts.RestoreMany(list);
                    break;
            }
        }
        catch (Exception ex)
        {
            Ui.Inform("随摘", $"操作失败，没有做任何修改：{ex.Message}", DialogIcon.Warning);
            return;
        }
        RefreshAll();
        ReloadCurrentDetailIfStale(force: true);
        Services.NotifyDataChanged();
        PushUndo(message, undo);
    }

    public void ImportDropped(IReadOnlyList<(string Title, string Text, string Method)> pieces, IReadOnlyList<string> skipped) =>
        ImportDropped(pieces.Select(p => new Suizhai.Ui.DroppedPiece(p.Title, p.Text, p.Method)).ToList(), skipped);

    internal void ImportDropped(IReadOnlyList<Suizhai.Ui.DroppedPiece> pieces, IReadOnlyList<string> skipped)
    {
        if (!ConfirmDiscardChanges()) return;
        var category = CurrentNav is { Kind: NavKind.Category, Id: { } c } ? c : CategoryStore.InboxId;
        var tag = CurrentNav is { Kind: NavKind.Tag } t ? t.Name : null;
        var ids = new List<long>();
        var problems = new List<string>(skipped);
        foreach (var (title, text, method, imagePath) in pieces)
        {
            if (string.IsNullOrWhiteSpace(text) && string.IsNullOrEmpty(imagePath)) { problems.Add($"{title}：没有文字"); continue; }
            if (TextUtil.ExceedsLimit(text)) { problems.Add($"{title}：超过 1 MB"); continue; }
            try
            {
                List<AttachmentFile> attachments = [];
                if (!string.IsNullOrEmpty(imagePath) && File.Exists(imagePath))
                {
                    var kind = AttachmentStore.KindOf(imagePath);
                    var img = Suizhai.Ui.ImageHelper.Load(imagePath);
                    if (AttachmentStore.Kinds.Contains(kind))
                        attachments.Add(Services.Attachments.Save(File.ReadAllBytes(imagePath), kind, img?.PixelWidth ?? 0, img?.PixelHeight ?? 0));
                    else if (img is not null)
                        attachments.Add(Suizhai.Ui.ImageHelper.Save(Services.Attachments, img));
                }
                ids.Add(Services.Excerpts.Add(new ExcerptDraft
                {
                    Body = text, CategoryId = category, Tags = tag is null ? [] : [tag], Attachments = attachments,
                    Source = new ExcerptSource { App = method == "drop-text" ? "拖入的文字" : "文件", Title = title, CaptureMethod = method },
                }));
            }
            catch (Exception ex) { problems.Add($"{title}：{ex.Message}"); }
        }
        if (ids.Count > 0)
        {
            RefreshAll();
            Services.NotifyDataChanged();
            if (ids.Count == 1 && Items.Any(r => r.Id == ids[0])) SelectFromCode([ids[0]]);
            PushUndo(ids.Count == 1 ? "已新建 1 条摘录" : $"已新建 {ids.Count} 条摘录", () => Services.Excerpts.MoveToTrashMany(ids));
        }
        if (problems.Count > 0)
            Ui.Inform("随摘", (ids.Count > 0 ? $"已新建 {ids.Count} 条，下面这些没有导入：\n\n" : "没有导入：\n\n") + string.Join("\n", problems.Take(12)),
                DialogIcon.Information);
    }

    // ---------- 星标、回顾、颜色、合并拆分与回收站 ----------

    [RelayCommand]
    void ToggleStar()
    {
        if (Pane == LibraryPane.Batch && SelectedIds.Count > 1 && CurrentNav?.Kind != NavKind.Trash)
        {
            var selected = SelectedIds.ToHashSet();
            var allStarred = Items.Where(r => selected.Contains(r.Id)).All(r => r.Starred);
            if (allStarred) Batch.UnstarCommand.Execute(null);
            else Batch.StarCommand.Execute(null);
            return;
        }
        if (Detail.CurrentId is not { } id || Detail.IsNew || Detail.InTrash || Pane != LibraryPane.Detail) return;
        var starred = !Detail.IsStarred;
        try { Services.Excerpts.SetStarred(id, starred); }
        catch (Exception ex) { Detail.SetStatus($"操作失败：{ex.Message}", error: true); return; }
        Detail.IsStarred = starred;
        Detail.SetStatus(starred ? "已加星标" : "已取消星标");
        if (starred) StarLit?.Invoke();
        Services.NotifyDataChanged();
    }

    [RelayCommand]
    public void StartReview()
    {
        if (!ConfirmDiscardChanges()) return;
        Palette.Close();
        ReviewSession.Start();
    }

    internal void OnReviewSessionClosed()
    {
        RefreshAll();
        Services.NotifyDataChanged();
    }

    internal bool IsInReview(long id) => Services.Reviews.Contains(id);

    public void AddToReview(IReadOnlyList<long> ids, string? what = null)
    {
        if (ids.Count == 0) return;
        var already = Services.Reviews.Get(ids).Select(i => i.ExcerptId).ToHashSet();
        var fresh = ids.Where(id => !already.Contains(id)).Distinct().ToList();
        if (fresh.Count == 0)
        {
            ShowToast(ids.Count == 1 ? "这条已经在回顾里了" : "这些都已经在回顾里了", canUndo: false);
            return;
        }
        int n;
        try { n = Services.Reviews.Add(fresh, DateTime.Today); }
        catch (Exception ex)
        {
            Ui.Inform("随摘", $"加入回顾失败：{ex.Message}", DialogIcon.Warning);
            return;
        }
        AfterReviewChange();
        PushUndo($"已把{what ?? ""} {n} 条加入回顾，今天就可以复习", () => Services.Reviews.Remove(fresh));
    }

    public void RemoveFromReview(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0) return;
        IReadOnlyList<Core.Review.ReviewItem> removed;
        try { removed = Services.Reviews.Remove(ids); }
        catch (Exception ex)
        {
            Ui.Inform("随摘", $"移出回顾失败：{ex.Message}", DialogIcon.Warning);
            return;
        }
        AfterReviewChange();
        if (removed.Count > 0) PushUndo($"已把 {removed.Count} 条移出回顾", () => Services.Reviews.Restore(removed));
    }

    [RelayCommand]
    void ToggleReview()
    {
        if (Pane == LibraryPane.Batch && SelectedIds.Count > 1)
        {
            Batch.AddToReviewCommand.Execute(null);
            return;
        }
        if (Pane != LibraryPane.Detail || Detail.CurrentId is not { } id || Detail.IsNew || Detail.InTrash) return;
        if (Detail.InReview) RemoveFromReview([id]);
        else AddToReview([id]);
    }

    void AfterReviewChange()
    {
        RefreshAll();
        if (Detail.CurrentId is { } id && !Detail.IsNew) Detail.InReview = Services.Reviews.Contains(id);
        Services.NotifyDataChanged();
    }

    public IReadOnlyList<MenuEntry> TagMenu(NavItem item)
    {
        if (item.Kind != NavKind.Tag) return [];
        return
        [
            new($"把“{item.Name}”的 {item.Count} 条加入回顾", () =>
            {
                var ids = Services.Excerpts.Query(new ExcerptFilter { Tag = item.Name }).Select(e => e.Id).ToList();
                AddToReview(ids, $"“{item.Name}”的");
            }),
            new("导出这个标签为 Markdown…", () => ExportAs("标签-" + item.Name, new ExcerptFilter { Tag = item.Name }, ExportFormat.Markdown)),
        ];
    }

    public void SetColor(IReadOnlyList<long> ids, int label)
    {
        if (ids.Count == 0) return;
        var before = ids.Select(Services.Excerpts.Get).OfType<Excerpt>().ToDictionary(e => e.Id, e => e.ColorLabel);
        try { Services.Excerpts.SetColorMany(ids.ToList(), label == 0 ? null : label); }
        catch (Exception ex)
        {
            Ui.Inform("随摘", $"操作失败：{ex.Message}", DialogIcon.Warning);
            return;
        }
        RefreshList();
        if (Detail.CurrentId is { } id && ids.Contains(id)) Detail.ColorLabel = label;
        Services.NotifyDataChanged();
        var text = label == 0 ? "已去掉颜色标签" : $"已标成{ColorLabels.Name(label)}色";
        if (ids.Count > 1) text = label == 0 ? $"已去掉 {ids.Count} 条的颜色标签" : $"已把 {ids.Count} 条标成{ColorLabels.Name(label)}色";
        PushUndo(text, () => Services.Excerpts.RestoreColors(before));
    }

    [RelayCommand]
    void ColorShortcut(object? parameter)
    {
        if (!int.TryParse(parameter?.ToString(), out var label) || label is < 0 or > ColorLabels.Count) return;
        if (Pane == LibraryPane.Batch && SelectedIds.Count > 1 && CurrentNav?.Kind != NavKind.Trash) SetColor(SelectedIds.ToList(), label);
        else if (Pane == LibraryPane.Detail && Detail.CurrentId is { } id && !Detail.IsNew && !Detail.InTrash && Detail.ColorLabel != label)
            SetColor([id], label);
    }

    public IReadOnlyList<MenuEntry> ColorMenu(IReadOnlyList<long> ids, int current) =>
        ColorChoices(current).Select(c => new MenuEntry(c.Label == 0 ? "去掉颜色" : c.Name, () => SetColor(ids, c.Label),
            SeparatorBefore: c.Label == 0, IsChecked: c.IsCurrent, IsEnabled: c.Label != 0 || current != 0,
            Swatch: c.Label == 0 ? "" : $"Label{c.Label}Brush", Gesture: c.Label == 0 ? "Ctrl+0" : $"Ctrl+{c.Label}")).ToList();

    public static IReadOnlyList<ColorChoice> ColorChoices(int current) =>
        [.. Enumerable.Range(1, ColorLabels.Count).Select(i => new ColorChoice(i, ColorLabels.Name(i), i == current)), new ColorChoice(0, "无", current == 0)];

    internal void MergeSelection()
    {
        var ids = SelectedIds.ToList();
        if (ids.Count < 2) return;
        if (!Ui.Confirm("合并为一条", $"把选中的 {ids.Count} 条合并成一条？\n\n按保存时间排好，正文之间空一行，备注和标签合在一起，保留最早那条的来源和分类；其余的移到回收站。",
                DialogIcon.Question, defaultOk: true)) return;
        MergeUndo undo;
        try { undo = Services.Excerpts.Merge(ids); }
        catch (Exception ex)
        {
            Batch.SetStatus($"合并失败：{ex.Message}", error: true);
            return;
        }
        SetSelection([]);
        RefreshAll();
        Services.NotifyDataChanged();
        if (Items.Any(r => r.Id == undo.KeptId)) SelectFromCode([undo.KeptId]);
        else LoadDetail(undo.KeptId);
        PushUndo($"已把 {ids.Count} 条合并为一条", () => Services.Excerpts.UndoMerge(undo));
    }

    internal void SplitCurrent(int start, int length) => SplitCurrent(id => Services.Excerpts.SplitOff(id, start, length));

    internal void SplitCurrent(string remaining, string piece) => SplitCurrent(id => Services.Excerpts.SplitOff(id, remaining, piece));

    void SplitCurrent(Func<long, long> split)
    {
        if (Detail.CurrentId is not { } id || Detail.IsNew || Detail.InTrash) return;
        if (!Detail.FlushAutoSave()) return;
        var oldBody = Services.Excerpts.Get(id)?.Body ?? "";
        long newId;
        try { newId = split(id); }
        catch (Exception ex)
        {
            Detail.SetStatus(ex.Message, error: true);
            return;
        }
        RefreshAll();
        Services.NotifyDataChanged();
        if (Items.Any(r => r.Id == newId)) SelectFromCode([newId]);
        else LoadDetail(id);
        PushUndo("已拆成一条新摘录", () => Services.Excerpts.UndoSplit(id, oldBody, newId));
    }

    [RelayCommand]
    void EmptyTrash()
    {
        var count = Services.Categories.TrashCount();
        if (!Ui.Confirm("清空回收站", $"清空回收站中的 {count} 条摘录？清空后无法恢复。", DialogIcon.Warning, defaultOk: false)) return;
        try { Services.Excerpts.EmptyTrash(); }
        catch (Exception ex) { Ui.Inform("随摘", $"清空失败：{ex.Message}", DialogIcon.None); return; }
        ShowEmptyDetail();
        Services.NotifyDataChanged();
    }
}
