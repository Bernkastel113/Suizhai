using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Suizhai.Core;
using Suizhai.Core.Export;
using Suizhai.Core.Storage;

namespace Suizhai.Library;

public sealed partial class LibraryViewModel
{
    // ---------- 命令面板 ----------

    [RelayCommand]
    void OpenPalette()
    {
        if (Palette.IsOpen) Palette.Close();
        else Palette.Open();
    }

    IReadOnlyList<PaletteItem> PaletteItems()
    {
        var items = new List<PaletteItem>();
        void Go(string title, string group, string icon, NavItem item) => items.Add(new PaletteItem(title, group, icon, () => TrySelectNav(item)));

        if (Pane == LibraryPane.Detail && Detail.CurrentId is { } id && !Detail.IsNew && !Detail.InTrash)
        {
            items.Add(new PaletteItem(Detail.IsStarred ? "取消星标" : "加星标", "这条摘录", "", () => ToggleStarCommand.Execute(null), "Ctrl+D"));
            items.Add(new PaletteItem("复制原文", "这条摘录", "", () => Detail.CopyBodyCommand.Execute(null)));
            items.Add(new PaletteItem("复制为 Markdown", "这条摘录", "", () => Detail.CopyMarkdownCommand.Execute(null)));
            items.Add(new PaletteItem(Detail.InReview ? "移出回顾" : "加入回顾", "这条摘录", "", () => ToggleReviewCommand.Execute(null), "Ctrl+R"));
            for (var c = 1; c <= ColorLabels.Count; c++)
            {
                var label = c;
                items.Add(new PaletteItem($"标成{ColorLabels.Name(c)}色", "这条摘录", "", () => SetColor([id], label)));
            }
            if (Detail.ColorLabel != 0) items.Add(new PaletteItem("去掉颜色标签", "这条摘录", "", () => SetColor([id], 0)));
            items.Add(new PaletteItem("移到回收站", "这条摘录", "", () => Detail.DeleteCommand.Execute(null), "Delete"));
            foreach (var c in _categories.Where(c => c.Id != Detail.Category?.Id))
                items.Add(new PaletteItem($"移到：{CategoryPath(c)}", "这条摘录", "", () => MoveCurrentTo(id, c)));
        }

        items.Add(new PaletteItem("新建备忘", "操作", "", () => NewMemoCommand.Execute(null), "Ctrl+N"));
        items.Add(new PaletteItem("新建分类", "操作", "", () => NewCategoryCommand.Execute(null)));
        if (_undo.LatestDescription is { } latestUndo) items.Add(new PaletteItem($"撤销：{latestUndo}", "操作", "", Undo, "Ctrl+Z"));
        items.Add(new PaletteItem(IsSidebarCollapsed ? "展开侧栏" : "收起侧栏", "操作", "", () => ToggleSidebarCommand.Execute(null), "Ctrl+B"));
        items.Add(new PaletteItem(IsFocusMode ? "退出专注阅读" : "专注阅读", "操作", "", () => ToggleFocusModeCommand.Execute(null), "F11"));
        if (CurrentNav?.Kind is not (NavKind.Trash or NavKind.SourceIndex or NavKind.Overview))
            items.Add(new PaletteItem(ExportCurrentHeader.TrimEnd('…'), "操作", "", () => ExportCurrentCommand.Execute(null)));
        items.Add(new PaletteItem("导出全部为 Markdown", "操作", "", () => ExportAllCommand.Execute(null)));
        items.Add(new PaletteItem("导入（Kindle、微信读书、Markdown、CSV、另一个随摘）…", "操作", "", Import));
        items.Add(new PaletteItem("导出全部数据（完整带走）…", "操作", "", ExportJson));
        items.Add(new PaletteItem("搜索写法说明", "操作", "", ShowSearchHelp));

        Go("全部", "视图", "", NavItems.First(n => n.Kind == NavKind.All));
        var due = Services.Reviews.DueCount(DateTime.Today);
        items.Add(new PaletteItem(due > 0 ? $"开始回顾（今天 {due} 条）" : "开始回顾", "操作", "", StartReview, "Ctrl+Shift+R"));
        Go("概览", "视图", "", NavItems.First(n => n.Kind == NavKind.Overview));
        Go("回顾", "视图", "", NavItems.First(n => n.Kind == NavKind.Review));
        Go("星标", "视图", "", NavItems.First(n => n.Kind == NavKind.Starred));
        Go("回收站", "视图", "", NavItems.First(n => n.Kind == NavKind.Trash));
        Go("全部来源", "视图", "", SourceIndexItem);
        items.Add(new PaletteItem("素材清单", "视图", "", RequestOpenMaterialListsWorkspace));

        foreach (var c in _categories)
            Go(CategoryPath(c), "分类", c.IsInbox ? "" : "", new NavItem
            {
                Kind = NavKind.Category, Id = c.Id, Name = c.Name, Count = c.TotalCount, IsInbox = c.IsInbox, ParentId = c.ParentId, HasChildren = c.HasChildren,
            });
        foreach (var v in Services.SavedViews.List())
            Go(v.Name, "智能视图", "", new NavItem { Kind = NavKind.SavedView, Id = v.Id, Name = v.Name, View = v });
        foreach (var t in Services.Excerpts.TagCounts())
            Go($"# {t.Name}", "标签", "", new NavItem { Kind = NavKind.Tag, Name = t.Name, Count = t.Count });
        foreach (var s in Services.Excerpts.SourceGroups(minCount: 1))
            items.Add(new PaletteItem(s.DisplayTitle, "来源", s.Url.Length > 0 ? "" : "", () => OpenSource(s)));

        items.Add(new PaletteItem("主题：跟随 Windows", "外观", "", () => Ui.SetTheme("system")));
        items.Add(new PaletteItem("主题：浅色", "外观", "", () => Ui.SetTheme("light")));
        items.Add(new PaletteItem("主题：深色", "外观", "", () => Ui.SetTheme("dark")));
        (string Title, SettingsPage Page)[] pages =
        [
            ("常规", SettingsPage.General),
            ("外观", SettingsPage.Appearance),
            ("快捷键", SettingsPage.Hotkeys),
            ("划词工具条", SettingsPage.Toolbar),
            ("同步到笔记", SettingsPage.NotesSync),
            ("数据与备份", SettingsPage.Backup),
            ("翻译", SettingsPage.Translation),
            ("关于", SettingsPage.About),
        ];
        foreach (var (title, page) in pages)
            items.Add(new PaletteItem($"设置：{title}", "设置", "", () => Ui.OpenSettings(page)));
        return items;
    }

    void MoveCurrentTo(long id, Category category)
    {
        if (!ConfirmDiscardChanges() || Services.Excerpts.Get(id) is not { } excerpt) return;
        var old = excerpt.CategoryId;
        try { Services.Excerpts.Move(id, category.Id); }
        catch (Exception ex)
        {
            Ui.Inform("随摘", $"移动失败：{ex.Message}", DialogIcon.Warning);
            return;
        }
        RefreshAll();
        if (Detail.CurrentId == id) LoadDetail(id);
        Services.NotifyDataChanged();
        PushUndo($"已移到「{category.Name}」", () => Services.Excerpts.Move(id, old));
    }

    // ---------- 2.1：旧正文的显示规则 ----------

    List<(long Id, string Body, string Escaped)> _markupChanges = [];
    [ObservableProperty] bool _markupNoticeVisible;
    [ObservableProperty] string _markupNoticeText = "";

    public void CheckMarkupRules()
    {
        if (Services.Settings.MarkupRulesVersion >= Core.Settings.AppSettings.CurrentMarkupRules) return;
        List<(long, string, string)> changes;
        int unfixable;
        try
        {
            (changes, unfixable) = _transfer.ScanMarkupRuleChanges();
        }
        catch (Exception ex)
        {
            Services.Log.Event("markup-rules-error", ex.GetType().Name);
            return;
        }
        Services.Log.Event("markup-rules", $"changed={changes.Count} unfixable={unfixable}");
        _markupChanges = changes;
        if (changes.Count == 0)
        {
            FinishMarkupRules();
            return;
        }
        MarkupNoticeText = $"新版本支持标题、斜体和删除线。有 {changes.Count} 条旧摘录里原来的 #、* 或 ~~ 现在会显示成这些格式。";
        MarkupNoticeVisible = true;
    }

    [RelayCommand]
    void KeepOldMarkup()
    {
        if (!ConfirmDiscardChanges()) return;
        var changes = _markupChanges;
        int n;
        try { n = Services.Excerpts.ReplaceBodies(changes.Select(c => (c.Id, c.Body, c.Escaped)).ToList()); }
        catch (Exception ex)
        {
            ShowToast($"处理失败：{ex.Message}", canUndo: false);
            return;
        }
        FinishMarkupRules();
        RefreshAll();
        if (Detail.CurrentId is { } id && !Detail.IsNew) LoadDetail(id);
        Services.NotifyDataChanged();
        PushUndo($"已让 {n} 条旧摘录保持原来的样子",
            () => Services.Excerpts.ReplaceBodies(changes.Select(c => (c.Id, c.Escaped, c.Body)).ToList()));
    }

    [RelayCommand]
    void AcceptNewMarkup() => FinishMarkupRules();

    void FinishMarkupRules()
    {
        MarkupNoticeVisible = false;
        _markupChanges = [];
        Services.Settings.MarkupRulesVersion = Core.Settings.AppSettings.CurrentMarkupRules;
        Ui.SaveSettings();
    }

    // ---------- 导出、导入 ----------

    [RelayCommand]
    void ExportCurrent() => ExportCurrentAs(ExportFormat.Markdown);

    [RelayCommand]
    void ExportAll() => ExportAs("全部", new ExcerptFilter(), ExportFormat.Markdown);

    (string Name, ExcerptFilter Filter, bool IsSource)? CurrentExportScope()
    {
        var view = CurrentNav;
        if (view is null || view.Kind is NavKind.Trash or NavKind.Header or NavKind.Overview or NavKind.SourceIndex) return null;
        return (view.Kind == NavKind.Tag ? "标签-" + view.Name : view.Name, FilterFor(view, search: ""), view.Kind == NavKind.Source);
    }

    void ExportCurrentAs(ExportFormat format)
    {
        if (CurrentExportScope() is { } scope) ExportAs(scope.Name, scope.Filter, format, scope.IsSource);
    }

    public IReadOnlyList<MenuEntry> ExportMenu()
    {
        var entries = new List<MenuEntry>();
        if (CurrentExportScope() is { } scope)
            entries.Add(new MenuEntry(scope.IsSource ? "把这个来源导出为" : $"导出“{CurrentNav!.Name}”为", () => { }, Children:
                LibraryTransferService.ExportFormats.Select(f => new MenuEntry(f.Format == ExportFormat.Markdown && scope.IsSource ? "Markdown 读书笔记…" : f.Label + "…",
                    () => ExportAs(scope.Name, scope.Filter, f.Format, scope.IsSource))).ToList()));
        entries.Add(new MenuEntry("导出全部为", () => { }, Children:
        [
            .. LibraryTransferService.ExportFormats.Select(f => new MenuEntry(f.Label + "…", () => ExportAs("全部", new ExcerptFilter(), f.Format))),
            new MenuEntry("全部数据（JSON，所有字段，完整带走）…", ExportJson, SeparatorBefore: true),
        ]));
        entries.Add(new MenuEntry("导入…", Import, SeparatorBefore: true));
        return entries;
    }

    internal void ExportAs(string scopeName, ExcerptFilter filter, ExportFormat format, bool sourceNote = false) =>
        _ = _transfer.ExportAsAsync(scopeName, filter, format, sourceNote, msg => ShowToast(msg, canUndo: false));

    void ExportJson() =>
        _ = _transfer.ExportJsonAsync(msg => ShowToast(msg, canUndo: false));

    [RelayCommand]
    void Import()
    {
        if (!ConfirmDiscardChanges()) return;
        var category = CurrentNav is { Kind: NavKind.Category, Id: { } c } ? c : CategoryStore.InboxId;
        if (Ui.Import(category) is not { Count: > 0 } ids) return;
        RefreshAll();
        Services.NotifyDataChanged();
        PushUndo($"已导入 {ids.Count} 条摘录", () => Services.Excerpts.MoveToTrashMany(ids.ToList()));
    }
}
