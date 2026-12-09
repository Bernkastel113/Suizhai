using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Suizhai.Core;
using Suizhai.Core.Search;
using Suizhai.Core.Storage;

namespace Suizhai.Library;

/// <summary>
/// 摘录库的状态与核心编排：侧栏（分类、标签、来源）、搜索与列表、回顾卡片，右侧详情（<see cref="Detail"/>）与批量面板（<see cref="Batch"/>）。
/// 按职责拆分为核心（本文件）、导航与分类/来源（Navigation）、筛选/拖放/条目操作（Actions）以及命令面板与导入导出（PaletteAndTransfer）。
/// </summary>
public sealed partial class LibraryViewModel : ObservableObject, IDisposable
{
    const int SidebarSourceLimit = 8;
    const int SidebarTagLimit = 12;

    readonly SynchronizationContext? _context;
    readonly DispatcherTimer _searchTimer;
    readonly UndoStack _undo = new();
    readonly LibraryTransferService _transfer;
    readonly Action _onDataChangedHandler;
    readonly Action _onSettingsChangedHandler;
    bool _settingSearch;
    bool _disposed;
    string? _openedSourceKey;
    DispatcherTimer? _toastTimer;

    internal AppServices Services { get; }
    internal ILibraryUi Ui { get; }

    public DetailViewModel Detail { get; }
    public BatchViewModel Batch { get; }
    public OverviewViewModel Overview { get; }
    public ReviewSessionViewModel ReviewSession { get; }
    public CommandPaletteViewModel Palette { get; }

    internal event Action<IReadOnlyList<long>>? MaterialListsRequested;
    internal event Action? OpenMaterialListsWorkspaceRequested;

    internal void RequestMaterialLists(IReadOnlyList<long> ids) => MaterialListsRequested?.Invoke(ids);
    internal void RequestOpenMaterialListsWorkspace() => OpenMaterialListsWorkspaceRequested?.Invoke();

    public LibraryViewModel(AppServices services, ILibraryUi ui)
    {
        Services = services;
        Ui = ui;
        _context = SynchronizationContext.Current;
        _transfer = new LibraryTransferService(services, ui);
        IsSidebarCollapsed = services.Settings.LibrarySidebarCollapsed;
        Detail = new DetailViewModel(this);
        Batch = new BatchViewModel(this);
        Overview = new OverviewViewModel(this);
        ReviewSession = new ReviewSessionViewModel(this);
        Palette = new CommandPaletteViewModel(PaletteItems);
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchTimer.Tick += (_, _) => FlushSearch();
        _onDataChangedHandler = () => Post(OnDataChanged);
        _onSettingsChangedHandler = () => Post(() => { if (_isShown) RefreshList(); else _refreshPending = true; });
        services.DataChanged += _onDataChangedHandler;
        services.SettingsChanged += _onSettingsChangedHandler;
        RefreshAll(initialKey: services.Settings.LibraryHome == "all" ? NavKind.All.ToString() : NavKind.Overview.ToString());
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Services.DataChanged -= _onDataChangedHandler;
        Services.SettingsChanged -= _onSettingsChangedHandler;
        Detail.Dispose();
        _searchTimer.Stop();
        _toastTimer?.Stop();
    }

    [ObservableProperty] bool _isOverview;

    /// <summary>排到界面线程的队列末尾执行（测试里没有界面线程时立即执行）。</summary>
    internal void Post(Action action)
    {
        if (_disposed) return;
        if (_context is null) action();
        else _context.Post(_ => { if (!_disposed) action(); }, null);
    }

    // ---------- 视图同步 ----------

    public bool IsSyncing { get; private set; }
    public IReadOnlyList<long> SelectedIds { get; private set; } = [];

    public event Action<IReadOnlyList<long>>? SelectionApplied;
    public event Action<string, bool>? HighlightRequested;
    public event Action<long>? RevealRequested;
    public event Action? FocusSearchRequested;
    public event Action? FocusBodyRequested;
    public event Action? StarLit;
    public event Action? ToastShown;

    void Sync(Action action)
    {
        var was = IsSyncing;
        IsSyncing = true;
        try { action(); }
        finally { IsSyncing = was; }
    }

    void SetSelection(IReadOnlyList<long> ids)
    {
        SelectedIds = ids;
        Sync(() => SelectionApplied?.Invoke(ids));
    }

    // ---------- 侧栏与列表的状态 ----------

    [ObservableProperty] IReadOnlyList<NavItem> _navItems = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQuickAll), nameof(IsQuickStarred), nameof(IsQuickReview), nameof(IsQuickSources), nameof(IsScopedNav))]
    NavItem? _currentNav;

    public bool IsQuickAll => CurrentNav?.Kind == NavKind.All;
    public bool IsQuickStarred => CurrentNav?.Kind == NavKind.Starred;
    public bool IsQuickReview => CurrentNav?.Kind == NavKind.Review;
    public bool IsQuickSources => CurrentNav?.Kind == NavKind.SourceIndex;
    public bool IsScopedNav => CurrentNav is not null && CurrentNav.Kind is not (NavKind.All or NavKind.Starred or NavKind.Review or NavKind.SourceIndex or NavKind.Overview);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverviewDueBadgeVisibility))]
    int _overviewDueCount;

    public System.Windows.Visibility OverviewDueBadgeVisibility => OverviewDueCount > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    [ObservableProperty] IReadOnlyList<ExcerptItem> _items = [];
    [ObservableProperty] string _searchText = "";
    [ObservableProperty] string _listHeader = "";
    [ObservableProperty] string? _listHeaderTip;
    [ObservableProperty] string _listCount = "";
    [ObservableProperty] EmptyState? _listEmpty;
    [ObservableProperty] bool _canEmptyTrash;
    [ObservableProperty] bool _isSourceView;
    [ObservableProperty] bool _canEditCategory;
    [ObservableProperty] bool _canExportCurrent;
    [ObservableProperty] string _exportCurrentHeader = "";
    [ObservableProperty] LibraryPane _pane = LibraryPane.Empty;
    [ObservableProperty] string _emptyStatus = "";
    [ObservableProperty] bool _isSidebarCollapsed;
    [ObservableProperty] bool _isFocusMode;

    [RelayCommand]
    void ClearSearch()
    {
        SetSearch("");
        RefreshList();
        FocusSearchRequested?.Invoke();
    }

    partial void OnIsSidebarCollapsedChanged(bool value)
    {
        if (Services.Settings.LibrarySidebarCollapsed == value) return;
        Services.Settings.LibrarySidebarCollapsed = value;
        Ui.SaveSettings();
    }

    [RelayCommand]
    void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

    [RelayCommand]
    void ToggleFocusMode() => IsFocusMode = !IsFocusMode;

    partial void OnSearchTextChanged(string value)
    {
        if (_settingSearch) return;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    public void FlushSearch()
    {
        _searchTimer.Stop();
        if (IsOverview && !string.IsNullOrWhiteSpace(SearchText))
        {
            LeaveOverview();
            return;
        }
        RefreshList();
    }

    void SetSearch(string text)
    {
        _settingSearch = true;
        SearchText = text;
        _settingSearch = false;
        _searchTimer.Stop();
    }

    // ---------- 刷新 ----------

    (long Id, bool Structural)? _ownSave;

    internal void NotifyDetailSaved(long id, bool structural)
    {
        _ownSave = (id, structural);
        Services.NotifyDataChanged();
    }

    bool TryUpdateRow(long id)
    {
        if (IsOverview || IsSourceIndex) return false;
        if (Items.FirstOrDefault(r => r.Id == id) is not { } row || Services.Excerpts.Summary(id) is not { } latest) return false;
        row.Update(latest);
        return true;
    }

    bool _isShown = true;
    bool _refreshPending;

    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (_isShown == value) return;
            _isShown = value;
            if (value && _refreshPending)
            {
                _refreshPending = false;
                OnDataChanged();
            }
        }
    }

    void OnDataChanged()
    {
        if (!_isShown)
        {
            _ownSave = null;
            _refreshPending = true;
            return;
        }
        if (_ownSave is { } own)
        {
            _ownSave = null;
            if (!own.Structural && TryUpdateRow(own.Id)) return;
        }
        RefreshAll();
        ReloadCurrentDetailIfStale();
    }

    void ReloadCurrentDetailIfStale(bool force = false)
    {
        if (Detail.CurrentId is not { } id || Detail.IsDirty || Detail.IsNew || Pane != LibraryPane.Detail) return;
        if (Services.Excerpts.Get(id) is not { } latest) return;
        if (force || Detail.IsStaleComparedTo(latest)) LoadDetail(id);
    }

    public void RefreshAll() => RefreshAll(null);

    public void RefreshList()
    {
        var view = CurrentNav;
        if (view is null) return;

        var keepSelected = SelectedIds.Count > 1 ? SelectedIds.ToHashSet() : null;

        IsSourceIndex = view.Kind == NavKind.SourceIndex;
        IsOverview = view.Kind == NavKind.Overview;
        FilterChips = SearchSyntax.Tokenize(SearchText).Where(t => t.IsFilter || t.Negated)
            .Select(t => new FilterChip(SearchSyntax.Describe(t), t)).ToList();
        CanSaveView = !string.IsNullOrWhiteSpace(SearchText) && view.Kind is not (NavKind.Trash or NavKind.SourceIndex or NavKind.Overview);

        if (IsOverview)
        {
            Sync(() => Items = []);
            SetSelection([]);
            ListEmpty = null;
            if (!Detail.IsNew && !Detail.IsDirty) ShowEmptyDetail();
            Overview.Refresh();
            return;
        }

        if (IsSourceIndex)
        {
            RefreshSourceIndex();
            return;
        }

        var sort = Sort;
        var items = Services.Excerpts.Query(FilterFor(view));
        var showCategory = view.Kind != NavKind.Category || view.Id is { } cid && _categories.Any(c => c.ParentId == cid);
        var query = EffectiveQuery(view);
        var groupBy = GroupByDate && sort switch
        {
            ExcerptSort.Updated => "updated",
            ExcerptSort.Created => "created",
            ExcerptSort.Default when view.Kind == NavKind.Trash => "deleted",
            ExcerptSort.Default when view.Kind != NavKind.Starred => "created",
            _ => null,
        } is { } g ? g : null;
        IsGrouped = groupBy is not null;
        var today = DateTime.Today;
        var time = view.Kind == NavKind.Trash ? ListTime.Deleted : sort == ExcerptSort.Updated ? ListTime.Updated : ListTime.Created;
        var rows = items.Select(e => new ExcerptItem(e, time, showCategory, query, groupBy switch
        {
            "updated" => LibraryFormat.DateGroup(e.UpdatedAt, today),
            "deleted" => LibraryFormat.DateGroup(e.DeletedAt ?? e.CreatedAt, today),
            "created" => LibraryFormat.DateGroup(e.CreatedAt, today),
            _ => "",
        })).ToList();

        IReadOnlyList<long> selection;
        var currentPresent = false;
        if (keepSelected is not null)
            selection = rows.Where(r => keepSelected.Contains(r.Id)).Select(r => r.Id).ToList();
        else
        {
            currentPresent = Detail.CurrentId is { } id && rows.Any(r => r.Id == id);
            selection = currentPresent ? [Detail.CurrentId!.Value] : [];
        }
        Sync(() => Items = rows);
        SetSelection(selection);

        var searching = !string.IsNullOrWhiteSpace(SearchText);
        ListHeader = view.Kind == NavKind.Tag ? "# " + view.Name : view.Name;
        ListHeaderTip = view.Tip;
        ListCount = $"{rows.Count} 条{(searching ? "匹配" : "")}";
        CanEmptyTrash = view.Kind == NavKind.Trash && rows.Count > 0;
        IsSourceView = view.Kind == NavKind.Source;
        ListEmpty = rows.Count > 0 ? null :
            searching ? new EmptyState("", "没有找到匹配的摘录", "换个词试试，或者用空格分开几个词（同时包含）。两个字的中文词也能搜到。",
                "清除搜索", ClearSearchCommand) :
            view.Kind == NavKind.SavedView ? new EmptyState("", "没有符合条件的摘录", $"这个智能视图的条件是：{view.View?.Query}。右键侧栏里的它可以修改。") :
            view.Kind == NavKind.Trash ? new EmptyState("", "回收站是空的", "删除的摘录会先放在这里，随时可以恢复。") :
            view.Kind == NavKind.Tag ? new EmptyState("", "没有带这个标签的摘录", "在这里新建的备忘会自动带上这个标签。", "新建备忘", NewMemoCommand) :
            view.Kind == NavKind.Source ? new EmptyState("", "这个来源下已经没有摘录了", "摘录可能被删除，或者合并到了别的来源。") :
            view.Kind == NavKind.Starred ? new EmptyState("", "还没有加星标的摘录",
                "打开一条摘录，点右上角的 ☆（或按 Ctrl+D），常用的内容就会集中在这里，快速搜索里也排在最前。") :
            view.Kind == NavKind.Review ? new EmptyState("", "还没有加入回顾的摘录",
                "打开一条摘录，点右上角的“加入回顾”（或按 Ctrl+R）。它会按 1、3、7、15、30、60 天的间隔出现在概览里，帮你记住。") :
            new EmptyState("", "这里还没有摘录",
                $"在任意软件里选中文字，点划词工具条，或按 {Services.Settings.CaptureHotkey} 保存。也可以自己写一条备忘。", "新建备忘", NewMemoCommand);

        if (keepSelected is not null)
        {
            if (selection.Count > 1) ShowBatch();
            else if (selection.Count == 1) LoadDetail(selection[0]);
            else ShowEmptyDetail();
            return;
        }
        if (!currentPresent && !Detail.IsNew && !Detail.IsDirty) ShowEmptyDetail();
        else RequestHighlight();
    }

    internal ExcerptFilter FilterFor(NavItem view, string? search = null) => new()
    {
        CategoryId = view.Kind == NavKind.Category ? view.Id : null,
        Tag = view.Kind == NavKind.Tag ? view.Name : null,
        Source = view.Kind == NavKind.Source ? view.Source?.Key : null,
        Starred = view.Kind == NavKind.Starred,
        InReview = view.Kind == NavKind.Review,
        Trash = view.Kind == NavKind.Trash,
        Search = view.Kind == NavKind.SavedView ? $"{view.View?.Query} {search ?? SearchText}".Trim() : search ?? SearchText,
        Sort = Sort,
    };

    string EffectiveQuery(NavItem? view) =>
        view?.Kind == NavKind.SavedView ? $"{view.View?.Query} {SearchText}".Trim() : SearchText;

    // ---------- 右侧面板与选择 ----------

    internal void RequestHighlight(bool jumpToFirst = false) =>
        HighlightRequested?.Invoke(Pane == LibraryPane.Detail && !Detail.IsNew ? EffectiveQuery(CurrentNav) : "", jumpToFirst);

    internal void ShowEmptyDetail()
    {
        Detail.Clear();
        Pane = LibraryPane.Empty;
        RequestHighlight();
    }

    internal void LoadDetail(long id)
    {
        if (!Detail.Load(id)) { ShowEmptyDetail(); return; }
        Pane = LibraryPane.Detail;
        RequestHighlight(jumpToFirst: true);
    }

    void ShowBatch()
    {
        Detail.Clear();
        Batch.Prepare(SelectedIds.Count, CurrentNav?.Kind == NavKind.Trash);
        Pane = LibraryPane.Batch;
        RequestHighlight();
    }

    public bool ConfirmDiscardChanges()
    {
        if (Detail.FlushAutoSave()) return true;
        if (!Ui.AskDiscardUnsaved(Detail.Status)) return false;
        Detail.DiscardChanges();
        return true;
    }

    public bool TrySelectNav(NavItem item)
    {
        if (item.IsAction)
        {
            RunNavAction(item);
            return false;
        }
        if (ReferenceEquals(item, CurrentNav)) return true;
        if (!ConfirmDiscardChanges()) return false;
        Sync(() => CurrentNav = item);
        if (item.Kind != NavKind.Source) _openedSourceKey = null;
        if (SelectedIds.Count > 1) SetSelection([]);
        UpdateCategoryButtons();
        RefreshList();
        return true;
    }

    public bool OnViewSelectionChanged(IReadOnlyList<long> ids) => ChangeSelection(ids, syncView: false);

    void SelectFromCode(IReadOnlyList<long> ids) => ChangeSelection(ids, syncView: true);

    bool ChangeSelection(IReadOnlyList<long> ids, bool syncView)
    {
        if (!ConfirmDiscardChanges())
        {
            SetSelection(Detail.CurrentId is { } current && Items.Any(r => r.Id == current) ? [current] : []);
            return false;
        }
        if (syncView) SetSelection(ids);
        else SelectedIds = ids;
        EmptyStatus = "";
        if (ids.Count > 1)
        {
            Batch.Status = "";
            ShowBatch();
        }
        else if (ids.Count == 1) LoadDetail(ids[0]);
        else if (!Detail.IsNew) ShowEmptyDetail();
        return true;
    }

    public void DeleteSelection()
    {
        if (SelectedIds.Count > 1)
        {
            if (CurrentNav?.Kind == NavKind.Trash) Batch.PurgeCommand.Execute(null);
            else Batch.TrashCommand.Execute(null);
        }
        else if (SelectedIds.Count == 1)
        {
            if (Detail.InTrash) Detail.PurgeCommand.Execute(null);
            else Detail.DeleteCommand.Execute(null);
        }
    }

    public bool ClearMultiSelection()
    {
        if (SelectedIds.Count <= 1) return false;
        SelectFromCode([]);
        return true;
    }

    internal int IndexOfCurrent() =>
        Detail.CurrentId is { } id ? Items.ToList().FindIndex(r => r.Id == id) : -1;

    internal void SelectNeighborAfterRemoval(int index)
    {
        ShowEmptyDetail();
        RefreshAll();
        var count = Items.Count;
        if (count > 0) SelectFromCode([Items[Math.Min(Math.Max(index, 0), count - 1)].Id]);
        Services.NotifyDataChanged();
    }

    // ---------- 撤销与提示条 ----------

    [ObservableProperty] string _toastText = "";
    [ObservableProperty] bool _toastVisible;
    [ObservableProperty] bool _toastCanUndo;

    public bool CanUndo => _undo.CanUndo;

    internal void PushUndo(string message, Action undo)
    {
        _undo.Push(message, undo);
        ShowToast(message, canUndo: true);
    }

    internal void ShowToast(string message, bool canUndo)
    {
        ToastText = message;
        ToastCanUndo = canUndo;
        ToastVisible = true;
        ToastShown?.Invoke();
        if (_toastTimer is null)
        {
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _toastTimer.Tick += (_, _) => DismissToast();
        }
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    [RelayCommand]
    void DismissToast()
    {
        _toastTimer?.Stop();
        ToastVisible = false;
    }

    [RelayCommand]
    public void Undo()
    {
        if (!_undo.CanUndo) return;
        if (!ConfirmDiscardChanges()) return;
        var entry = _undo.Pop()!;
        try { entry.Undo(); }
        catch (Exception ex)
        {
            Services.Log.Event("undo-error", ex.GetType().Name);
            ShowToast($"撤销失败：{ex.Message}", canUndo: false);
            return;
        }
        RefreshAll();
        ReloadCurrentDetailIfStale(force: true);
        Services.NotifyDataChanged();
        ShowToast($"已撤销：{entry.Description}", canUndo: false);
    }

    public void ClearUndo()
    {
        _undo.Clear();
        DismissToast();
    }

    // ---------- 跳转、新建与保存 ----------

    public void OpenTag(string tag)
    {
        if (!ConfirmDiscardChanges()) return;
        SetSearch("");
        Services.Settings.SidebarCollapsedGroups.Remove(NavGroup.Tags);
        if (NavItems.All(n => n.Key != $"t:{tag}")) _showAllTags = true;
        RefreshAllAndSelect($"t:{tag}");
    }

    internal void OpenExcerpt(long id)
    {
        if (Items.Any(r => r.Id == id))
        {
            if (!ConfirmDiscardChanges()) return;
            SelectFromCode([id]);
            RevealRequested?.Invoke(id);
        }
        else ShowExcerpt(id, "");
    }

    public void LeaveOverview()
    {
        if (CurrentNav?.Kind == NavKind.Overview && ConfirmDiscardChanges()) RefreshAllAndSelect(NavKind.All.ToString());
    }

    public void ShowDay(DateTime day)
    {
        if (!ConfirmDiscardChanges()) return;
        if (CurrentNav?.Kind != NavKind.All) RefreshAllAndSelect(NavKind.All.ToString());
        SetSearch($"after:{day:yyyy-MM-dd} before:{day.AddDays(1):yyyy-MM-dd}");
        RefreshList();
    }

    public void SearchFor(string text)
    {
        if (!ConfirmDiscardChanges()) return;
        if (CurrentNav?.Kind != NavKind.All) RefreshAllAndSelect(NavKind.All.ToString());
        SetSearch(text);
        RefreshList();
        FocusSearchRequested?.Invoke();
    }

    public void ShowExcerpt(long id, string query)
    {
        if (!ConfirmDiscardChanges()) return;
        if (CurrentNav?.Kind != NavKind.All) RefreshAllAndSelect(NavKind.All.ToString());
        SetSearch(query);
        RefreshList();

        if (Items.All(r => r.Id != id) && query.Length > 0)
        {
            SetSearch("");
            RefreshList();
        }
        if (Items.All(r => r.Id != id)) return;
        SelectFromCode([id]);
        if (Detail.CurrentId != id) LoadDetail(id);
        RevealRequested?.Invoke(id);
    }

    [RelayCommand]
    void NewMemo()
    {
        if (!ConfirmDiscardChanges()) return;
        if (CurrentNav?.Kind is NavKind.Trash or NavKind.SourceIndex or NavKind.Overview) RefreshAllAndSelect(NavKind.All.ToString());
        SetSelection([]);
        Detail.BeginNew(CurrentNav);
        Pane = LibraryPane.Detail;
        RequestHighlight();
        FocusBodyRequested?.Invoke();
    }

    [RelayCommand]
    void SaveDetail()
    {
        if (Pane == LibraryPane.Detail && !Detail.InTrash) Detail.FlushAutoSave();
    }

    [RelayCommand]
    void OpenSettings() => Ui.OpenSettings();

#if DEBUG
    public void DebugSelect(int sourceIndex, int excerptIndex, string? query)
    {
        if (CurrentNav?.Kind == NavKind.Overview && (excerptIndex >= 0 || query is not null || sourceIndex != -1))
            RefreshAllAndSelect(NavKind.All.ToString());
        if (query is not null)
        {
            SetSearch(query);
            RefreshList();
        }
        if (sourceIndex == -2 && NavItems.FirstOrDefault(r => r.Kind == NavKind.Starred) is { } starredRow) TrySelectNav(starredRow);
        if (sourceIndex >= 0 && NavItems.Where(r => r.Kind == NavKind.Source).ElementAtOrDefault(sourceIndex) is { } row) TrySelectNav(row);
        if (excerptIndex >= 0 && excerptIndex < Items.Count) SelectFromCode([Items[excerptIndex].Id]);
    }

    public void DebugShowSources() => TrySelectNav(SourceIndexItem);

    public void DebugOpenPicker()
    {
        if (Detail.Source is { } source) Ui.PickSource(source, Services.Excerpts.SourceGroups(minCount: 1));
    }
#endif
}
