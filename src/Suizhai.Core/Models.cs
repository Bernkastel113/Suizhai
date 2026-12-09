using Suizhai.Core.Storage;

namespace Suizhai.Core;

public sealed class Category
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public bool IsInbox { get; init; }

    /// <summary>直接放在这个分类里的未删除摘录数（不含子分类）。</summary>
    public int Count { get; init; }

    /// <summary>上级分类（最多两级）；顶层分类为 null。</summary>
    public long? ParentId { get; init; }

    /// <summary>加上子分类里的摘录数（选中上级分类时显示的就是这么多）。</summary>
    public int TotalCount { get; init; }

    public bool HasChildren { get; init; }

    public bool IsChild => ParentId is not null;

    /// <summary>下拉框里显示的名称：子分类前面缩进。</summary>
    public string DisplayName => IsChild ? "　　" + Name : Name;
}

/// <summary>列表的排序方式。Default：一般按保存时间，回收站按删除时间，星标按加星标的时间。</summary>
public enum ExcerptSort { Default, Created, Updated, Source, Length }

/// <summary>新摘录的来源信息，由提取模块填写。</summary>
public sealed class ExcerptSource
{
    public string App { get; init; } = "";
    public string Process { get; init; } = "";
    public string Title { get; init; } = "";
    public string Url { get; init; } = "";
    public string CaptureMethod { get; init; } = "";
}

public sealed class ExcerptDraft
{
    public string Body { get; init; } = "";
    public string Translation { get; init; } = "";
    public string Note { get; init; } = "";
    public long CategoryId { get; init; } = CategoryStore.InboxId;
    public IReadOnlyList<string> Tags { get; init; } = [];
    public ExcerptSource Source { get; init; } = new();

    /// <summary>已经写进附件文件夹的图片（截图摘录）。有图片时正文可以是空的。</summary>
    public IReadOnlyList<Storage.AttachmentFile> Attachments { get; init; } = [];

    /// <summary>保存时间（导入时保留原来的时间），null 表示现在。</summary>
    public DateTime? CreatedAt { get; init; }

    public bool Starred { get; init; }
    public int? ColorLabel { get; init; }
}

public sealed class Excerpt
{
    public long Id { get; init; }
    public string Body { get; init; } = "";
    public string Translation { get; init; } = "";
    public string Note { get; init; } = "";
    public long CategoryId { get; init; }
    public string CategoryName { get; init; } = "";
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string SourceApp { get; init; } = "";
    public string SourceProcess { get; init; } = "";
    public string SourceTitle { get; init; } = "";
    public string SourceUrl { get; init; } = "";
    public string CaptureMethod { get; init; } = "";
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
    public DateTime? DeletedAt { get; init; }

    /// <summary>加星标的时间，没有星标时为 null。</summary>
    public DateTime? StarredAt { get; init; }
    public bool IsStarred => StarredAt is not null;

    /// <summary>颜色标签 1–5（见 <see cref="ColorLabels"/>），没有时为 null。</summary>
    public int? ColorLabel { get; init; }
}

/// <summary>摘录的颜色标签：1 红、2 橙、3 黄、4 绿、5 蓝。和星标互不影响，不算修改内容。</summary>
public static class ColorLabels
{
    public const int Count = 5;
    public static readonly string[] Names = ["红", "橙", "黄", "绿", "蓝"];

    public static string Name(int label) => label is >= 1 and <= Count ? Names[label - 1] : "";

    /// <summary>"红"、"red"、"1" 都认；认不出来返回 null。</summary>
    public static int? Parse(string value)
    {
        var v = value.Trim().ToLowerInvariant();
        var i = Array.IndexOf(Names, v);
        if (i >= 0) return i + 1;
        return v switch
        {
            "red" or "红色" => 1,
            "orange" or "橙色" => 2,
            "yellow" or "黄色" => 3,
            "green" or "绿色" => 4,
            "blue" or "蓝色" => 5,
            _ => int.TryParse(v, out var n) && n is >= 1 and <= Count ? n : null,
        };
    }
}

/// <summary>列表用的精简摘录，只带正文开头。</summary>
public sealed class ExcerptSummary
{
    public long Id { get; init; }
    public string Preview { get; init; } = "";
    public string Note { get; init; } = "";
    public string CategoryName { get; init; } = "";
    public string Tags { get; init; } = "";
    public string SourceApp { get; init; } = "";
    public string SourceTitle { get; init; } = "";
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
    public DateTime? DeletedAt { get; init; }
    public bool Starred { get; init; }
    public int? ColorLabel { get; init; }

    /// <summary>第一张图片的文件名（列表里的缩略图），没有图片时为 null。</summary>
    public string? Thumbnail { get; init; }

    /// <summary>是否带有译文（列表展示轻量「双语」标签）。</summary>
    public bool HasTranslation { get; init; }
}

/// <summary>"合并为一条"的撤销信息：保留的那条原来的内容，以及被合并掉（移到回收站）的那些。</summary>
public sealed record MergeUndo(long KeptId, string Body, string Note, IReadOnlyList<string> Tags, DateTime? StarredAt, int? ColorLabel,
    IReadOnlyList<long> Trashed, IReadOnlyList<(long AttachmentId, long ExcerptId)>? MovedImages = null, string Translation = "");

public sealed class ExcerptFilter
{
    /// <summary>null 表示全部分类。上级分类包含它的子分类。</summary>
    public long? CategoryId { get; init; }

    public ExcerptSort Sort { get; init; }
    public bool Trash { get; init; }
    public string Search { get; init; } = "";

    /// <summary>只看带这个标签的摘录，null 表示不限。</summary>
    public string? Tag { get; init; }

    /// <summary>只看这个来源（<see cref="SourceGroup.Key"/>）的摘录，null 表示不限。</summary>
    public string? Source { get; init; }

    /// <summary>只看加了星标的摘录，按加星标的时间从新到旧排列。</summary>
    public bool Starred { get; init; }

    /// <summary>只看加入了回顾的摘录。</summary>
    public bool InReview { get; init; }

    /// <summary>星标的排在前面（快速搜索用），其余仍按保存时间。</summary>
    public bool StarredFirst { get; init; }

    /// <summary>最多返回多少条，null 表示不限。</summary>
    public int? Limit { get; init; }
}

public sealed record DuplicateInfo(long Id, string CategoryName, DateTime CreatedAt);

public enum AppendOutcome
{
    Appended,
    /// <summary>上一条里已经有这段文字，没有重复追加。</summary>
    AlreadyContained,
    /// <summary>上一条已被删除（或进了回收站）。</summary>
    Missing,
    /// <summary>追加后会超过 1 MB 上限。</summary>
    TooLong,
}

public sealed record AppendResult(AppendOutcome Outcome, string CategoryName = "");

/// <summary>标签及使用它的未删除摘录数。</summary>
public sealed record TagCount(string Name, int Count);

/// <summary>
/// 同一个来源（同一个网页，或同一个程序里同一个窗口标题）的摘录。
/// Key 有网页链接时按链接（忽略 # 后面的部分和末尾的 /），没有时按进程名和窗口标题。
/// </summary>
public sealed record SourceGroup(string Key, string Title, string App, string Url, int Count, DateTime LastAt,
    string? CustomTitle = null, int MergedCount = 0)
{
    /// <summary>自动生成的名称：去掉浏览器、程序名后缀；没有标题时用网址的域名。</summary>
    public string AutoTitle => SourceNames.Display(Title, App, Url);

    /// <summary>显示用的名称：用户重命名过就用自定义名称。</summary>
    public string DisplayTitle => CustomTitle is { Length: > 0 } custom ? custom : AutoTitle;
}
