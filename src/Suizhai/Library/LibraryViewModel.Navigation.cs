using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Suizhai.Core;
using Suizhai.Core.Search;
using Suizhai.Core.Storage;

namespace Suizhai.Library;

public sealed partial class LibraryViewModel
{
    bool _showAllTags;
    static readonly NavItem SourceIndexItem = new() { Kind = NavKind.SourceIndex, Name = "全部来源" };
    IReadOnlyList<Category> _categories = [];

    [ObservableProperty] bool _isSourceIndex;
    [ObservableProperty] IReadOnlyList<SourceCard> _sourceCards = [];

    bool IsGroupCollapsed(string group) => Services.Settings.SidebarCollapsedGroups.Contains(group);

    void RefreshAll(string? initialKey)
    {
        var key = CurrentNav?.Key ?? initialKey ?? NavKind.All.ToString();
        var categories = _categories = Services.Categories.List();

        var dueCount = Services.Reviews.DueCount(DateTime.Today);
        OverviewDueCount = dueCount;
        var rows = new List<NavItem>
        {
            new() { Kind = NavKind.Overview, Name = "概览", Count = dueCount },
            new() { Kind = NavKind.All, Name = "全部", Count = Services.Categories.TotalCount() },
            new() { Kind = NavKind.Starred, Name = "星标", Count = Services.Excerpts.StarredCount() },
            new() { Kind = NavKind.Review, Name = "回顾", Count = Services.Reviews.Count() },
        };

        var hidden = new List<NavItem>();
        void AddGroup(string group, string title, IEnumerable<NavItem> items, NavItem? more = null)
        {
            var collapsed = IsGroupCollapsed(group);
            rows.Add(new NavItem { Kind = NavKind.Header, Name = title, Group = group, IsCollapsed = collapsed });
            if (collapsed)
            {
                hidden.AddRange(items);
                return;
            }
            rows.AddRange(items);
            if (more is not null) rows.Add(more);
        }

        AddGroup(NavGroup.Categories, "分类", categories.Select(c => new NavItem
        {
            Kind = NavKind.Category, Id = c.Id, Name = c.Name, Count = c.TotalCount, IsInbox = c.IsInbox,
            ParentId = c.ParentId, HasChildren = c.HasChildren,
        }));

        var views = Services.SavedViews.List();
        if (views.Count > 0)
            AddGroup(NavGroup.Views, "智能视图", views.Select(v => new NavItem
            {
                Kind = NavKind.SavedView, Id = v.Id, Name = v.Name, View = v,
                Count = Services.Excerpts.Count(new ExcerptFilter { Search = v.Query }),
            }));

        var tags = Services.Excerpts.TagCounts();
        if (tags.Count > 0)
        {
            var shown = _showAllTags ? tags : tags.Take(SidebarTagLimit).ToList();
            if (CurrentNav is { Kind: NavKind.Tag } currentTag && shown.All(t => t.Name != currentTag.Name)
                && tags.FirstOrDefault(t => t.Name == currentTag.Name) is { } kept)
                shown = [.. shown, kept];
            AddGroup(NavGroup.Tags, "标签", shown.Select(t => new NavItem { Kind = NavKind.Tag, Name = t.Name, Count = t.Count }),
                tags.Count > SidebarTagLimit
                    ? new NavItem { Kind = NavKind.ShowMore, Group = NavGroup.Tags, Name = _showAllTags ? "收起" : $"显示全部 {tags.Count} 个标签" }
                    : null);
        }

        var allSources = Services.Excerpts.SourceGroups(minCount: 1);
        var sources = allSources.Where(s => s.Count >= 2).Take(SidebarSourceLimit).ToList();
        var keep = CurrentNav is { Kind: NavKind.Source, Source: { } current } ? current.Key : _openedSourceKey;
        if (keep is not null && sources.All(s => s.Key != keep))
        {
            if (Services.Excerpts.SourceGroupByKey(keep) is { } extra) sources.Insert(0, extra);
            else if (keep == _openedSourceKey) _openedSourceKey = null;
        }
        if (allSources.Count > 0)
            AddGroup(NavGroup.Sources, "来源",
                sources.Select(s => new NavItem { Kind = NavKind.Source, Name = s.DisplayTitle, Count = s.Count, Source = s }),
                new NavItem { Kind = NavKind.ShowMore, Group = NavGroup.Sources, Name = $"查看全部 {allSources.Count} 个来源" });

        rows.Add(new NavItem { Kind = NavKind.Trash, Name = "回收站", Count = Services.Categories.TrashCount() });

        Sync(() =>
        {
            NavItems = rows;
            CurrentNav = key == SourceIndexItem.Key ? SourceIndexItem
                : rows.FirstOrDefault(r => r.Key == key) ?? hidden.FirstOrDefault(r => r.Key == key) ?? rows.First(r => r.Kind == NavKind.All);
        });
        Detail.ReplaceCategories(categories);

        UpdateCategoryButtons();
        RefreshList();
    }

    void RunNavAction(NavItem item)
    {
        if (item.Kind == NavKind.Header)
        {
            var groups = Services.Settings.SidebarCollapsedGroups;
            if (!groups.Remove(item.Group)) groups.Add(item.Group);
            Ui.SaveSettings();
            RefreshAll();
        }
        else if (item.Group == NavGroup.Tags)
        {
            _showAllTags = !_showAllTags;
            RefreshAll();
        }
        else if (item.Group == NavGroup.Sources)
            TrySelectNav(SourceIndexItem);
    }

    void RefreshSourceIndex()
    {
        var terms = SearchSyntax.HighlightTerms(SearchText);
        var cards = Services.Excerpts.SourceGroups(minCount: 1)
            .Where(s => terms.All(t => s.DisplayTitle.Contains(t, StringComparison.OrdinalIgnoreCase)
                                       || s.Url.Contains(t, StringComparison.OrdinalIgnoreCase) || s.App.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .Select(s => new SourceCard { Source = s })
            .ToList();
        SourceCards = cards;
        IsGrouped = false;
        Sync(() => Items = []);
        SetSelection([]);
        ListHeader = "全部来源";
        ListHeaderTip = null;
        ListCount = $"{cards.Count} 个来源";
        CanEmptyTrash = false;
        IsSourceView = false;
        ListEmpty = cards.Count > 0 ? null
            : terms.Count > 0 ? new EmptyState("", "没有找到匹配的来源", "按来源名称、网址或程序名搜索。", "清除搜索", ClearSearchCommand)
            : new EmptyState("", "还没有来源", "从网页、文档里摘录的内容会按来源归在一起。");
        if (!Detail.IsNew && !Detail.IsDirty) ShowEmptyDetail();
    }

    public void OpenSourceCard(SourceCard card) => OpenSource(card.Source);

    void UpdateCategoryButtons()
    {
        CanEditCategory = CurrentNav is { Kind: NavKind.Category, IsInbox: false };
        CanExportCurrent = CurrentNav?.Kind is not (NavKind.Trash or NavKind.Overview);
        ExportCurrentHeader = CurrentNav?.Kind switch
        {
            NavKind.Tag => "导出当前标签为 Markdown…",
            NavKind.Review => "导出回顾中的摘录为 Markdown…",
            NavKind.SavedView => "导出这个智能视图为 Markdown…",
            NavKind.Source => "把这个来源导出为读书笔记…",
            NavKind.Starred => "导出星标摘录为 Markdown…",
            _ => "导出当前分类为 Markdown…",
        };
    }

    void RefreshAllAndSelect(string key)
    {
        RefreshAll();
        if (NavItems.FirstOrDefault(r => r.Key == key) is { } row) TrySelectNav(row);
    }

    // ---------- 智能视图 ----------

    [RelayCommand]
    void SaveSearchAsView()
    {
        var query = EffectiveQuery(CurrentNav);
        if (string.IsNullOrWhiteSpace(query)) return;
        var name = Ui.AskText("保存为智能视图", $"名称（条件：{query}）", SearchSyntax.HighlightTerms(query).FirstOrDefault() ?? "");
        if (name is null) return;
        try
        {
            var id = Services.SavedViews.Create(name, query);
            SetSearch("");
            Services.Settings.SidebarCollapsedGroups.Remove(NavGroup.Views);
            RefreshAllAndSelect($"v{id}");
        }
        catch (InvalidOperationException ex)
        {
            Ui.Inform("随摘", ex.Message, DialogIcon.Warning);
        }
    }

    public IReadOnlyList<MenuEntry> ViewMenu(NavItem item)
    {
        if (item.View is not { } view) return [];
        return
        [
            new("修改条件…", () => EditView(view)),
            new("重命名…", () => RenameView(view)),
            new("删除", () => DeleteView(view), SeparatorBefore: true),
        ];
    }

    void EditView(SavedView view)
    {
        var query = Ui.AskText("修改智能视图", "搜索条件（写法和搜索框一样）", view.Query);
        if (query is null || query == view.Query) return;
        RunViewChange(() => Services.SavedViews.Update(view.Id, view.Name, query));
    }

    void RenameView(SavedView view)
    {
        var name = Ui.AskText("重命名智能视图", "名称", view.Name);
        if (name is null || name == view.Name) return;
        RunViewChange(() => Services.SavedViews.Update(view.Id, name, view.Query));
    }

    void DeleteView(SavedView view)
    {
        RunViewChange(() => Services.SavedViews.Delete(view.Id));
        PushUndo($"已删除智能视图「{view.Name}」", () => Services.SavedViews.Create(view.Name, view.Query));
    }

    void RunViewChange(Action change)
    {
        try { change(); }
        catch (InvalidOperationException ex)
        {
            Ui.Inform("随摘", ex.Message, DialogIcon.Warning);
            return;
        }
        RefreshAll();
    }

    // ---------- 分类 ----------

    [RelayCommand]
    void NewCategory() => CreateCategory(null);

    void CreateCategory(NavItem? parent)
    {
        var name = Ui.AskText(parent is null ? "新建分类" : $"在「{parent.Name}」下新建子分类", "分类名称");
        if (name is null) return;
        try
        {
            var id = Services.Categories.Create(name, parent?.Id);
            Services.Settings.SidebarCollapsedGroups.Remove(NavGroup.Categories);
            if (ConfirmDiscardChanges()) RefreshAllAndSelect($"c{id}");
            Services.NotifyDataChanged();
        }
        catch (InvalidOperationException ex)
        {
            Ui.Inform("随摘", ex.Message, DialogIcon.Warning);
        }
    }

    public IReadOnlyList<MenuEntry> CategoryMenu(NavItem item)
    {
        if (item.Kind != NavKind.Category || item.Id is not { } id) return [];
        var entries = new List<MenuEntry>();
        if (!item.IsInbox && !item.IsChildCategory) entries.Add(new MenuEntry("新建子分类…", () => CreateCategory(item)));
        if (item.IsInbox)
        {
            entries.Add(new MenuEntry("新建分类…", () => CreateCategory(null)));
            return entries;
        }
        entries.Add(new MenuEntry("重命名…", () => RenameCategory(item)));
        var targets = new List<MenuEntry>();
        if (item.IsChildCategory) targets.Add(new MenuEntry("顶层", () => MoveCategoryTo(item, null, int.MaxValue)));
        if (!item.HasChildren)
            targets.AddRange(_categories.Where(c => !c.IsInbox && !c.IsChild && c.Id != id && c.Id != item.ParentId)
                .Select(c => new MenuEntry(c.Name, () => MoveCategoryTo(item, c.Id, int.MaxValue))));
        if (targets.Count > 0) entries.Add(new MenuEntry("移到", () => { }, Children: targets));
        entries.Add(new MenuEntry("删除分类…", () => DeleteCategory(item), SeparatorBefore: true));
        return entries;
    }

    [RelayCommand]
    void RenameCategory(NavItem? item)
    {
        item ??= CurrentNav;
        if (item is not { Kind: NavKind.Category, IsInbox: false, Id: { } id }) return;
        var name = Ui.AskText("重命名分类", "新名称", item.Name);
        if (name is null || name == item.Name) return;
        try
        {
            Services.Categories.Rename(id, name);
            RefreshAll();
            Services.NotifyDataChanged();
        }
        catch (InvalidOperationException ex)
        {
            Ui.Inform("随摘", ex.Message, DialogIcon.Warning);
        }
    }

    [RelayCommand]
    void DeleteCategory(NavItem? item)
    {
        item ??= CurrentNav;
        if (item is not { Kind: NavKind.Category, IsInbox: false, Id: { } id }) return;
        if (!ConfirmDiscardChanges()) return;
        var children = _categories.Where(c => c.ParentId == id).ToList();
        var own = _categories.FirstOrDefault(c => c.Id == id)?.Count ?? item.Count;
        var message = $"删除分类「{item.Name}」？\n\n其中的 {own} 条摘录会移回收件箱，不会被删除。";
        if (children.Count > 0) message += $"\n它的 {children.Count} 个子分类会变成顶层分类，里面的摘录不动。";
        if (!Ui.Confirm("删除分类", message, DialogIcon.Question, defaultOk: false)) return;

        var name = item.Name;
        var parent = item.ParentId;
        var index = SiblingIndex(id, parent);
        var members = Services.Excerpts.Query(new ExcerptFilter { CategoryId = id }).Select(e => e.Id)
            .Where(e => Services.Excerpts.Get(e)?.CategoryId == id).ToList();
        try
        {
            Services.Categories.Delete(id);
            if (CurrentNav?.Key == item.Key) RefreshAllAndSelect($"c{CategoryStore.InboxId}");
            else RefreshAll();
            Services.NotifyDataChanged();
            PushUndo($"已删除分类「{name}」", () =>
            {
                var restored = Services.Categories.Create(name, parent);
                Services.Categories.Move(restored, parent, index);
                if (members.Count > 0) Services.Excerpts.MoveMany(members, restored);
                foreach (var child in children) Services.Categories.Move(child.Id, restored, int.MaxValue);
            });
        }
        catch (Exception ex)
        {
            Ui.Inform("随摘", $"删除失败：{ex.Message}", DialogIcon.Warning);
        }
    }

    int SiblingIndex(long id, long? parent) =>
        _categories.Where(c => c.ParentId == parent && !c.IsInbox).Select(c => c.Id).ToList().IndexOf(id) is var i and >= 0 ? i : int.MaxValue;

    void MoveCategoryTo(NavItem item, long? parent, int index)
    {
        if (item.Id is not { } id) return;
        var (oldParent, oldIndex) = (item.ParentId, SiblingIndex(id, item.ParentId));
        try { Services.Categories.Move(id, parent, index); }
        catch (InvalidOperationException ex)
        {
            Ui.Inform("随摘", ex.Message, DialogIcon.Warning);
            return;
        }
        RefreshAll();
        Services.NotifyDataChanged();
        if (parent != oldParent)
            PushUndo(parent is { } p ? $"已把「{item.Name}」移到「{_categories.FirstOrDefault(c => c.Id == p)?.Name}」下面" : $"已把「{item.Name}」移到顶层",
                () => Services.Categories.Move(id, oldParent, oldIndex));
    }

    public enum DropPosition { Before, After, Into }

    public bool CanDropCategory(NavItem dragged, NavItem target, DropPosition position)
    {
        if (dragged.Kind != NavKind.Category || target.Kind != NavKind.Category || dragged.IsInbox || dragged.Id == target.Id) return false;
        return position switch
        {
            DropPosition.Into => !target.IsInbox && !target.IsChildCategory && !dragged.HasChildren && dragged.ParentId != target.Id,
            DropPosition.Before => !target.IsInbox && (!target.IsChildCategory || !dragged.HasChildren),
            _ => target.IsInbox ? true : !target.IsChildCategory || !dragged.HasChildren,
        };
    }

    public void DropCategory(NavItem dragged, NavItem target, DropPosition position)
    {
        if (!CanDropCategory(dragged, target, position) || target.Id is not { } targetId) return;
        if (position == DropPosition.Into)
        {
            MoveCategoryTo(dragged, targetId, int.MaxValue);
            return;
        }
        var parent = target.IsInbox ? null : target.ParentId;
        var siblings = _categories.Where(c => c.ParentId == parent && !c.IsInbox && c.Id != dragged.Id).Select(c => c.Id).ToList();
        var index = target.IsInbox ? 0 : siblings.IndexOf(targetId) + (position == DropPosition.After ? 1 : 0);
        MoveCategoryTo(dragged, parent, index);
    }

    string CategoryPath(Category c) =>
        c.ParentId is { } p && _categories.FirstOrDefault(x => x.Id == p) is { } parent ? $"{parent.Name} / {c.Name}" : c.Name;

    // ---------- 来源：重命名、合并、拆分 ----------

    public IReadOnlyList<MenuEntry> SourceMenu(SourceGroup group)
    {
        var source = Services.Excerpts.SourceGroupByKey(group.Key) ?? group;
        var entries = new List<MenuEntry>
        {
            new("重命名来源…", () => RenameSource(source)),
            new("合并到其他来源…", () => MergeSource(source)),
        };
        if (source.MergedCount > 0)
            entries.Add(new MenuEntry($"拆分：恢复合并进来的 {source.MergedCount} 个来源", () => SplitSource(source), SeparatorBefore: true));
        return entries;
    }

    void RenameSource(SourceGroup source)
    {
        var name = Ui.AskText("重命名来源", $"显示名称（留空恢复为「{source.AutoTitle}」）",
            source.CustomTitle ?? source.DisplayTitle, allowEmpty: true);
        if (name is null || name == (source.CustomTitle ?? "")) return;
        if (name == source.AutoTitle) name = "";
        RunSourceChange(() => Services.Excerpts.RenameSource(source.Key, name), keepKey: source.Key,
            name.Length > 0 ? $"已重命名为「{name}」。" : "已恢复自动名称。");
    }

    internal void MergeSource(SourceGroup source)
    {
        var all = Services.Excerpts.SourceGroups(minCount: 1);
        if (all.Count <= 1)
        {
            Ui.Inform("合并来源", "还没有其他来源可以合并。", DialogIcon.Information);
            return;
        }
        if (Ui.PickSource(source, all) is not { } target) return;
        RunSourceChange(() => Services.Excerpts.MergeSource(source.Key, target.Key), keepKey: target.Key,
            $"已把「{source.DisplayTitle}」的 {source.Count} 条合并到「{target.DisplayTitle}」。");
    }

    void SplitSource(SourceGroup source)
    {
        if (!Ui.Confirm("拆分来源", $"把合并进「{source.DisplayTitle}」的 {source.MergedCount} 个来源拆出来，恢复成各自独立的来源？",
                DialogIcon.Question, defaultOk: true)) return;
        RunSourceChange(() => Services.Excerpts.SplitSource(source.Key), keepKey: source.Key, "已拆分。");
    }

    void RunSourceChange(Action change, string keepKey, string done)
    {
        try { change(); }
        catch (Exception ex)
        {
            Ui.Inform("随摘", $"操作失败：{ex.Message}", DialogIcon.Warning);
            return;
        }
        if (CurrentNav?.Kind == NavKind.Source)
        {
            _openedSourceKey = keepKey;
            RefreshAllAndSelect($"s:{keepKey}");
        }
        Services.NotifyDataChanged();
        if (Detail.CurrentId is { } id && !Detail.IsNew && Services.Excerpts.Get(id) is { } current) Detail.UpdateSourceLink(current);
        if (Pane == LibraryPane.Detail) Detail.SetStatus(done);
        else EmptyStatus = done;
    }

    internal void OpenSource(SourceGroup source)
    {
        if (!ConfirmDiscardChanges()) return;
        _openedSourceKey = source.Key;
        SetSearch("");
        RefreshAllAndSelect($"s:{source.Key}");
    }
}
