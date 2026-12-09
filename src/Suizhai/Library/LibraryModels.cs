using System.Globalization;
using System.Windows;
using Suizhai.Core;
using Suizhai.Core.Storage;

namespace Suizhai.Library;

/// <summary>
/// 侧栏一行的种类。Header 是可以折叠的分组标题；ShowMore 是分组末尾的"显示全部…"；
/// SourceIndex 是"全部来源"页（不在侧栏里，从来源分组的"查看全部来源"进入）。
/// Overview 是概览首页（中间和右边合成一页）；Review 是加入了回顾的摘录。
/// </summary>
public enum NavKind { All, Starred, Category, Trash, Tag, Source, SavedView, SourceIndex, Header, ShowMore, Overview, Review }

/// <summary>侧栏的分组。</summary>
public static class NavGroup
{
    public const string Categories = "categories";
    public const string Views = "views";
    public const string Tags = "tags";
    public const string Sources = "sources";
}

/// <summary>右侧显示什么：空白提示、单条详情，或多选时的批量面板。</summary>
public enum LibraryPane { Empty, Detail, Batch }

/// <summary>侧栏的一行：全部、星标、分类、标签、来源、智能视图、回收站，以及分组标题和"显示全部"。</summary>
public sealed class NavItem
{
    public NavKind Kind { get; init; }
    public long? Id { get; init; }
    public string Name { get; init; } = "";
    public int Count { get; init; }
    public bool IsInbox { get; init; }

    /// <summary>来源视图：分组键和这个来源的信息。</summary>
    public SourceGroup? Source { get; init; }

    /// <summary>智能视图：保存的搜索。</summary>
    public SavedView? View { get; init; }

    /// <summary>分组标题、"显示全部"所属的分组（<see cref="NavGroup"/>）。</summary>
    public string Group { get; init; } = "";

    /// <summary>分组标题：这个分组折叠着。</summary>
    public bool IsCollapsed { get; init; }

    /// <summary>分类：上级分类（子分类缩进显示）；HasChildren 表示它下面有子分类。</summary>
    public long? ParentId { get; init; }
    public bool HasChildren { get; init; }

    public string Key => Kind switch
    {
        NavKind.Category => $"c{Id}",
        NavKind.Tag => $"t:{Name}",
        NavKind.Source => $"s:{Source?.Key}",
        NavKind.SavedView => $"v{View?.Id}",
        NavKind.Header => $"h:{Group}",
        NavKind.ShowMore => $"m:{Group}",
        _ => Kind.ToString(),
    };

    /// <summary>不是一个可以打开的视图（分组标题、"显示全部"）：点了执行动作，不改变选中项。</summary>
    public bool IsAction => Kind is NavKind.Header or NavKind.ShowMore;
    public bool ShowInRail => Kind is NavKind.All or NavKind.Overview or NavKind.Starred or NavKind.Review or NavKind.Trash || IsInbox;

    public bool IsChildCategory => Kind == NavKind.Category && ParentId is not null;

    /// <summary>子分类往右缩进。</summary>
    public Thickness Indent => IsChildCategory ? new Thickness(18, 0, 0, 0) : new Thickness(0);

    /// <summary>分组标题前的箭头：展开 ▾ / 折叠 ▸。</summary>
    public string Chevron => IsCollapsed ? "" : "";

    public Visibility AddButtonVisibility => Kind == NavKind.Header && Group == NavGroup.Categories ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ShowMoreVisibility => Kind == NavKind.ShowMore ? Visibility.Visible : Visibility.Collapsed;

    public string? Tip => Source is { } s
        ? string.Join("\n", new[]
        {
            s.DisplayTitle, s.Url, $"{s.Count} 条摘录",
            s.MergedCount > 0 ? $"合并了 {s.MergedCount} 个来源" : "",
            "右键可以重命名、合并",
        }.Where(x => x.Length > 0))
        : View is { } v ? $"{v.Query}\n右键可以修改条件、重命名、删除"
        : null;

    /// <summary>侧栏收起时鼠标悬停显示的名称和数量。</summary>
    public string CompactTip => Kind == NavKind.Overview ? Count > 0 ? $"概览　今天要复习 {Count} 条" : "概览" : $"{Name}　{Count}";

    /// <summary>侧栏右边的数字。概览显示今天要复习的条数，没有时不显示。</summary>
    public string CountText => Kind == NavKind.Overview && Count == 0 ? "" : Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>分组标题。</summary>
    public bool IsHeader => Kind == NavKind.Header;
    public Visibility HeaderVisibility => IsHeader ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RowVisibility => Kind is NavKind.Header or NavKind.ShowMore ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Segoe Fluent Icons 字形。</summary>
    public string Icon => Kind switch
    {
        NavKind.Source => Source?.Url.Length > 0 ? "" : "",
        NavKind.Starred => "",
        NavKind.Tag => "",
        NavKind.SavedView => "",
        NavKind.Header or NavKind.ShowMore => "",
        NavKind.All => "",
        NavKind.Overview => "",
        NavKind.Review => "",
        NavKind.Trash => "",
        NavKind.SourceIndex => "",
        _ => IsInbox ? "" : IsChildCategory ? "" : "",
    };
}

/// <summary>"全部来源"页里的一张卡片。</summary>
public sealed class SourceCard
{
    public required SourceGroup Source { get; init; }
    public string Title => Source.DisplayTitle;
    public string Icon => Source.Url.Length > 0 ? "" : "";

    /// <summary>网址的域名，或者程序名。</summary>
    public string Site => Uri.TryCreate(Source.Url, UriKind.Absolute, out var uri) ? uri.Host : Source.App;

    /// <summary>概览"最近在读"：这一周摘录了几条（0 表示不显示）。</summary>
    public int RecentCount { get; init; }

    public string Meta => string.Join(" · ", new[]
    {
        Site, RecentCount > 0 ? $"这周 {RecentCount} 条，共 {Source.Count} 条" : $"{Source.Count} 条", "最近 " + LibraryFormat.Time(Source.LastAt),
        Source.MergedCount > 0 ? $"合并了 {Source.MergedCount} 个来源" : "",
    }.Where(x => x.Length > 0));
}

/// <summary>搜索框下面的一个筛选胶囊，点 × 去掉这个条件。</summary>
public sealed record FilterChip(string Label, Core.Search.SearchToken Token);

/// <summary>列表一行显示哪个时间：保存时间、修改时间，回收站里是删除时间。</summary>
public enum ListTime { Created, Updated, Deleted }

/// <summary>
/// 摘录列表的一行。元信息、标签这些显示用的文字等到这一行真的显示出来（列表是虚拟化的，一屏只有二三十行）才计算，
/// 一万条的列表刷新时只建对象，不做格式化。自动保存后用 <see cref="Update"/> 原地更新这一行，不用重建整个列表。
/// </summary>
public sealed class ExcerptItem(ExcerptSummary summary, ListTime time, bool showCategory, string query, string group)
    : System.ComponentModel.INotifyPropertyChanged
{
    ExcerptSummary _summary = summary;
    string? _meta;
    string? _timeText;
    string? _subMeta;

    public long Id => _summary.Id;
    public string Preview => _summary.Preview.Length > 0 ? _summary.Preview : _summary.Thumbnail is not null ? "（图片）" : "（空白）";
    public string SourceTitle => SourceNames.Clean(_summary.SourceTitle, _summary.SourceApp);
    public string DisplayTitle => SourceTitle.Length > 0 ? SourceTitle : Preview;
    public string SourceGlyph => _summary.SourceTitle.Length > 0 ? "" : "";

    public string TimeText => _timeText ??= LibraryFormat.Time(time switch
    {
        ListTime.Deleted => _summary.DeletedAt ?? _summary.CreatedAt,
        ListTime.Updated => _summary.UpdatedAt,
        _ => _summary.CreatedAt,
    });

    public string SubMeta => _subMeta ??= string.Join(" · ", new[]
    {
        showCategory ? _summary.CategoryName : "",
        _summary.SourceApp,
    }.Where(s => s.Length > 0));

    public string Meta => _meta ??= string.Join(" · ", new[]
    {
        TimeText,
        showCategory ? _summary.CategoryName : "",
        _summary.SourceApp,
    }.Where(s => s.Length > 0));

    public string Tooltip => _summary.Tags.Length > 0 ? $"{Meta}\n{_summary.Tags}" : Meta;

    /// <summary>当前搜索词，用于在预览里高亮命中部分。</summary>
    public string Query { get; } = query;

    /// <summary>按日期分组时的组名（今天、昨天、本周、本月、9月、2025年）。</summary>
    public string Group { get; } = group;

    public bool Starred => _summary.Starred;
    public string StarGlyph => Starred ? "" : "";
    public Visibility StarVisibility => Starred ? Visibility.Visible : Visibility.Collapsed;

    public bool HasTranslation => _summary.HasTranslation;
    public Visibility BilingualVisibility => HasTranslation ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>颜色标签 1–5，0 表示没有。</summary>
    public int ColorLabel => _summary.ColorLabel ?? 0;
    public Visibility ColorDotVisibility => ColorLabel > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>第一张图片的文件名（列表右边的缩略图），没有图片时为 null。</summary>
    public string? Thumbnail => _summary.Thumbnail;
    public Visibility ThumbnailVisibility => Thumbnail is null ? Visibility.Collapsed : Visibility.Visible;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>换成最新的内容（自动保存之后），界面上这一行跟着变。</summary>
    public void Update(ExcerptSummary latest)
    {
        _summary = latest;
        _meta = null;
        _timeText = null;
        _subMeta = null;
        // 空字符串表示所有属性都变了
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(string.Empty));
    }
}
/// <summary>详情里的一张图片。</summary>
public sealed record ImageItem(Attachment Attachment, string Path)
{
    public string FileName => Attachment.FileName;
    public string Tip => Attachment.Width > 0 ? $"{Attachment.Width} × {Attachment.Height}　点击放大" : "点击放大";
}

/// <summary>详情里"关联摘录"的一项：手动关联的可以取消，引用关系只能看。</summary>
public sealed record RelatedItem(long Id, string Preview, string Meta, RelationKind Kind)
{
    public string KindText => Kind switch { RelationKind.Linked => "关联", RelationKind.References => "引用了", _ => "被引用" };
    public Visibility UnlinkVisibility => Kind == RelationKind.Linked ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>颜色标签选择器里的一个色点（0 表示"去掉颜色"）。</summary>
public sealed record ColorChoice(int Label, string Name, bool IsCurrent)
{
    public string Tip => Label == 0 ? "去掉颜色标签" : $"{Name}色标签";
}

/// <summary>空列表的说明：图标、标题、提示，以及一个可点的下一步（可以没有）。</summary>
public sealed record EmptyState(string Icon, string Title, string Hint, string? ActionText = null, System.Windows.Input.ICommand? Action = null)
{
    public Visibility ActionVisibility => ActionText is null ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>右键菜单里的一项。Children 不为空时是子菜单（Run 不用）；IsChecked 为 true 时前面打勾。</summary>
public sealed record MenuEntry(string Header, Action Run, bool SeparatorBefore = false, IReadOnlyList<MenuEntry>? Children = null,
    bool IsChecked = false, bool IsEnabled = true, string? Swatch = null, string? Gesture = null);

public enum DialogIcon { None, Information, Question, Warning, Error }


/// <summary>设置窗口的页面标识（与 SettingsWindow.xaml 页面顺序一一对应）。</summary>
public enum SettingsPage
{
    General = 0,
    Appearance = 1,
    Hotkeys = 2,
    Toolbar = 3,
    NotesSync = 4,
    Backup = 5,
    Translation = 6,
    About = 7,
}

/// <summary>
/// 摘录库视图模型需要的界面操作：弹窗、选文件夹、剪贴板、打开链接、设置窗口。
/// 由 LibraryWindow 实现；测试里换成假的实现。
/// </summary>
public interface ILibraryUi
{
    /// <summary>修改没能自动保存（reason 是原因，例如正文为空）："放弃这些修改吗？"。返回 true 表示放弃并继续，false 表示留下来接着改。</summary>
    bool AskDiscardUnsaved(string reason);

    /// <summary>确定 / 取消。defaultOk 为 false 时默认按钮是"取消"（删除类操作）。</summary>
    bool Confirm(string title, string message, DialogIcon icon, bool defaultOk);

    /// <summary>是 / 否。</summary>
    bool AskYesNo(string title, string message, DialogIcon icon);

    void Inform(string title, string message, DialogIcon icon);

    /// <summary>输入一行文字；取消返回 null。</summary>
    string? AskText(string title, string label, string initial = "", bool allowEmpty = false);

    SourceGroup? PickSource(SourceGroup from, IReadOnlyList<SourceGroup> all);

    string? PickFolder(string title);

    void RevealInExplorer(string path);

    /// <summary>复制到剪贴板；剪贴板被占用时返回 false。</summary>
    bool SetClipboard(string text);

    /// <summary>用浏览器打开链接；失败时返回原因。</summary>
    string? OpenUrl(Uri uri);
    string? OpenTextFragment(Uri uri) => OpenUrl(uri);

    /// <summary>打开设置；page 是要显示的页。</summary>
    void OpenSettings(SettingsPage? page = null);

    /// <summary>换主题："system"、"light" 或 "dark"（立即生效并保存）。</summary>
    void SetTheme(string theme);

    /// <summary>搜索并选一条摘录（关联摘录）；取消返回 null。exclude 不出现在结果里。</summary>
    long? PickExcerpt(string title, long? exclude);

    /// <summary>放大查看一张图片（可以复制、在文件夹中显示）。</summary>
    void ShowImage(string path, string title);

    /// <summary>打开导入窗口（选文件、预览、导入）。返回新建的摘录 id；取消或没有导入返回 null。</summary>
    IReadOnlyList<long>? Import(long defaultCategory);

    void SaveSettings();
}

internal static class LibraryFormat
{
    /// <summary>按日期分组的组名：今天、昨天、本周、本月，今年更早的按月（9月），往年按年（2025年）。</summary>
    public static string DateGroup(DateTime utc, DateTime today)
    {
        var day = utc.ToLocalTime().Date;
        if (day >= today) return "今天";
        if (day == today.AddDays(-1)) return "昨天";
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        if (day >= weekStart) return "本周";
        if (day.Year == today.Year && day.Month == today.Month) return "本月";
        if (day.Year == today.Year) return $"{day.Month}月";
        return $"{day.Year}年";
    }

    /// <summary>今天 / 昨天 / 几月几日，和列表、详情用同一种写法。</summary>
    public static string Time(DateTime utc)
    {
        var local = utc.ToLocalTime();
        var today = DateTime.Today;
        if (local.Date == today) return "今天 " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (local.Date == today.AddDays(-1)) return "昨天 " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return local.ToString(local.Year == today.Year ? "M月d日 HH:mm" : "yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture);
    }
}
