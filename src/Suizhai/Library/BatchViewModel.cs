using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Suizhai.Core;

namespace Suizhai.Library;

/// <summary>多选时右侧的批量整理面板：移动分类、加标签、星标、移到回收站；在回收站里是恢复和彻底删除。</summary>
public sealed partial class BatchViewModel : ObservableObject
{
    readonly LibraryViewModel _owner;

    internal BatchViewModel(LibraryViewModel owner) => _owner = owner;

    AppServices Services => _owner.Services;

    [ObservableProperty] string _title = "";
    [ObservableProperty] string _trashText = "";
    [ObservableProperty] bool _inTrash;
    [ObservableProperty] IReadOnlyList<Category> _categories = [];
    [ObservableProperty] Category? _category;
    [ObservableProperty] string _tagsText = "";
    [ObservableProperty] string _status = "";
    [ObservableProperty] bool _statusIsError;

    /// <summary>没填标签就点了"添加"：让标签输入框获得焦点。</summary>
    public event Action? FocusTagsRequested;

    internal void Prepare(int count, bool inTrash)
    {
        var categories = Services.Categories.List();
        var previous = Category?.Id;
        Categories = categories;
        Category = categories.FirstOrDefault(c => c.Id == previous)
                   ?? categories.FirstOrDefault(c => !c.IsInbox) ?? categories.FirstOrDefault();
        Title = $"已选择 {count} 条";
        TrashText = $"把这 {count} 条移到回收站";
        InTrash = inTrash;
    }

    internal void SetStatus(string message, bool error = false)
    {
        StatusIsError = error;
        Status = message;
    }

    /// <summary>
    /// 执行一次批量操作，成功后刷新（选中状态会保留）并显示结果。
    /// captureUndo 在操作之前调用，记下撤销需要的原状态，返回撤销动作（不能撤销的操作不传）。
    /// </summary>
    void Run(Func<List<long>, string> action, Func<List<long>, Action>? captureUndo = null)
    {
        var ids = _owner.SelectedIds.ToList();
        if (ids.Count == 0) return;
        string message;
        Action? undo;
        try
        {
            undo = captureUndo?.Invoke(ids);
            message = action(ids);
        }
        catch (Exception ex)
        {
            Services.Log.Event("batch-error", ex.GetType().Name);
            SetStatus($"操作失败，没有做任何修改：{ex.Message}", error: true);
            return;
        }
        _owner.RefreshAll();
        Services.NotifyDataChanged();
        // 条目还选着就在批量面板里显示结果；都移出当前列表了（例如移到回收站）就显示在空白页上
        if (_owner.Pane == LibraryPane.Batch) SetStatus(message);
        else if (_owner.Pane == LibraryPane.Detail) _owner.Detail.SetStatus(message);
        else _owner.EmptyStatus = message;
        if (undo is not null) _owner.PushUndo(message.TrimEnd('。'), undo);
    }

    [RelayCommand]
    void Move()
    {
        if (Category is not { } category) return;
        Run(ids => $"已把 {Services.Excerpts.MoveMany(ids, category.Id)} 条移到「{category.Name}」。", ids =>
        {
            // 撤销：每条移回原来的分类
            var before = ids.Select(Services.Excerpts.Get).OfType<Excerpt>().GroupBy(e => e.CategoryId)
                .ToDictionary(g => g.Key, g => g.Select(e => e.Id).ToList());
            return () =>
            {
                foreach (var (cat, members) in before) Services.Excerpts.MoveMany(members, cat);
            };
        });
    }

    [RelayCommand]
    void AddTags()
    {
        var tags = TextUtil.ParseTags(TagsText);
        if (tags.Count == 0)
        {
            SetStatus("请先填写要添加的标签。", error: true);
            FocusTagsRequested?.Invoke();
            return;
        }
        Run(ids => $"已给 {Services.Excerpts.AddTagsMany(ids, tags)} 条加上标签：{string.Join("、", tags)}。", ids =>
        {
            // 撤销：只去掉每条上新加的标签，原来就有的保留
            var added = new Dictionary<long, IReadOnlyList<string>>();
            foreach (var e in ids.Select(Services.Excerpts.Get).OfType<Excerpt>())
                added[e.Id] = tags.Where(t => !e.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
            return () => Services.Excerpts.RemoveTagsMany(added);
        });
        TagsText = "";
    }

    /// <summary>撤销星标：只把这次真正改了的那些改回去。</summary>
    Func<List<long>, Action> UndoStars(bool starred) => ids =>
    {
        var changed = ids.Select(Services.Excerpts.Get).OfType<Excerpt>().Where(e => e.IsStarred != starred).Select(e => e.Id).ToList();
        return () => Services.Excerpts.SetStarredMany(changed, !starred);
    };

    [RelayCommand]
    void Star() => Run(ids => $"已给 {Services.Excerpts.SetStarredMany(ids, true)} 条加上星标。", UndoStars(true));

    [RelayCommand]
    void Unstar() => Run(ids => $"已取消 {Services.Excerpts.SetStarredMany(ids, false)} 条的星标。", UndoStars(false));

    /// <summary>颜色标签：参数是 0–5（0 去掉颜色）。</summary>
    [RelayCommand]
    void SetColor(object? parameter)
    {
        if (!int.TryParse(parameter?.ToString(), out var label) || label is < 0 or > ColorLabels.Count) return;
        _owner.SetColor(_owner.SelectedIds.ToList(), label);
        SetStatus(label == 0 ? "已去掉颜色标签。" : $"已标成{ColorLabels.Name(label)}色。");
    }

    [RelayCommand]
    void AddToReview() => _owner.AddToReview(_owner.SelectedIds.ToList());

    [RelayCommand]
    void RemoveFromReview() => _owner.RemoveFromReview(_owner.SelectedIds.ToList());

    [RelayCommand]
    void Merge() => _owner.MergeSelection();

    [RelayCommand]
    void AddToMaterialList()
    {
        if (InTrash) return;
        var selected = _owner.SelectedIds.ToHashSet();
        var ordered = _owner.Items.Where(row => selected.Contains(row.Id)).Select(row => row.Id).ToList();
        if (ordered.Count > 0) _owner.RequestMaterialLists(ordered);
    }

    [RelayCommand]
    void Trash() => Run(ids => $"已把 {Services.Excerpts.MoveToTrashMany(ids)} 条移到回收站。",
        ids => () => Services.Excerpts.RestoreMany(ids));

    [RelayCommand]
    void Restore() => Run(ids => $"已恢复 {Services.Excerpts.RestoreMany(ids)} 条。",
        ids => () => Services.Excerpts.MoveToTrashMany(ids));

    [RelayCommand]
    void Purge()
    {
        var count = _owner.SelectedIds.Count;
        if (!_owner.Ui.Confirm("彻底删除", $"彻底删除选中的 {count} 条摘录？删除后无法恢复。", DialogIcon.Warning, defaultOk: false)) return;
        Run(ids => $"已彻底删除 {Services.Excerpts.DeletePermanentlyMany(ids)} 条。");
    }
}
