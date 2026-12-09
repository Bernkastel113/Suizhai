using CommunityToolkit.Mvvm.ComponentModel;
using Suizhai.Core.Search;

namespace Suizhai.Library;

/// <summary>命令面板里的一项：跳到某个视图，或者执行一个操作。</summary>
public sealed record PaletteItem(string Title, string Group, string Icon, Action Run, string Shortcut = "")
{
    /// <summary>匹配用的文字：标题，加上分组名（"分类 技术"也能找到"技术"）。</summary>
    internal string SearchText => $"{Group} {Title}";
}

/// <summary>
/// 命令面板（Ctrl+K）：输入几个字（或拼音首字母）就能跳到分类、标签、来源、智能视图，
/// 或者执行新建、导出、切换主题、打开设置、移动当前摘录等操作。
/// </summary>
public sealed partial class CommandPaletteViewModel(Func<IReadOnlyList<PaletteItem>> source) : ObservableObject
{
    const int MaxResults = 60;

    IReadOnlyList<PaletteItem> _all = [];

    [ObservableProperty] bool _isOpen;
    [ObservableProperty] string _query = "";
    [ObservableProperty] IReadOnlyList<PaletteItem> _results = [];
    [ObservableProperty] int _selectedIndex = -1;

    public void Open()
    {
        _all = source();
        Query = "";
        Filter();
        IsOpen = true;
    }

    public void Close() => IsOpen = false;

    partial void OnQueryChanged(string value) => Filter();

    void Filter()
    {
        var query = Query.Trim();
        Results = query.Length == 0
            ? _all.Take(MaxResults).ToList()
            : _all.Select(i => (Item: i, Score: Math.Max(FuzzyMatch.Score(i.Title, query), FuzzyMatch.Score(i.SearchText, query) - 1)))
                .Where(x => x.Score >= 0)
                .OrderByDescending(x => x.Score)
                .Select(x => x.Item)
                .Take(MaxResults)
                .ToList();
        SelectedIndex = Results.Count > 0 ? 0 : -1;
    }

    public void Move(int delta)
    {
        if (Results.Count == 0) return;
        SelectedIndex = Math.Clamp(SelectedIndex + delta, 0, Results.Count - 1);
    }

    /// <summary>执行选中的一项（先关掉面板，再执行，执行时可能弹出对话框）。</summary>
    public void Execute(PaletteItem? item = null)
    {
        item ??= SelectedIndex >= 0 && SelectedIndex < Results.Count ? Results[SelectedIndex] : null;
        if (item is null) return;
        Close();
        item.Run();
    }
}
