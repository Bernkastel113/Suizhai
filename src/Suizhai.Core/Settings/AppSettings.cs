using System.Text;
using System.Text.Json;

namespace Suizhai.Core.Settings;

/// <summary>窗口位置和大小（设备无关像素）。</summary>
public sealed class WindowBounds
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}

public sealed class AppSettings
{
    public string CaptureHotkey { get; set; } = "Ctrl+Alt+S";
    public string LibraryHotkey { get; set; } = "Ctrl+Alt+K";
    public string SearchHotkey { get; set; } = "Ctrl+Alt+F";
    public string OcrHotkey { get; set; } = "Ctrl+Alt+O";

    // ---- 外观 ----
    /// <summary>"system"（跟随 Windows）、"light" 或 "dark"。</summary>
    public string Theme { get; set; } = "system";

    /// <summary>阅读字体（正文、快速搜索预览）。空表示和界面一样用微软雅黑。</summary>
    public string ReadingFont { get; set; } = "";

    /// <summary>阅读字号（14–20）。</summary>
    public double ReadingFontSize { get; set; } = 15.5;

    /// <summary>行距倍数（行高 = 字号 × 倍数）。</summary>
    public double ReadingLineSpacing { get; set; } = 1.8;

    /// <summary>摘录列表的密度："comfortable"（两行预览 + 标签）或 "compact"（一行预览）。</summary>
    public string ListDensity { get; set; } = "comfortable";

    // ---- 快速保存窗口 ----
    /// <summary>精简模式：只显示正文、分类和保存，标签、备注、链接收在"更多"里。</summary>
    public bool QuickCaptureCompact { get; set; } = true;

    /// <summary>从同一个网站 / 程序摘录时，默认选上次存的分类。</summary>
    public bool RememberSourceCategory { get; set; } = true;

    /// <summary>最近保存用过的分类（最近的在前，最多 3 个），显示成可以点的小按钮。</summary>
    public List<long> RecentCategoryIds { get; set; } = [];

    // ---- 摘录库窗口 ----
    /// <summary>上次关闭时的窗口位置和大小（设备无关像素），null 表示第一次打开。</summary>
    public WindowBounds? LibraryBounds { get; set; }

    public double LibrarySidebarWidth { get; set; } = 216;
    public double LibraryListWidth { get; set; } = 336;
    public bool LibrarySidebarCollapsed { get; set; } = true;

    /// <summary>摘录列表的排序（ExcerptSort 的名字），按日期分组。</summary>
    public string LibrarySort { get; set; } = "Default";
    public bool LibraryGroupByDate { get; set; }

    /// <summary>侧栏里折叠起来的分组（categories、views、tags、sources）。</summary>
    public List<string> SidebarCollapsedGroups { get; set; } = [];

    // ---- 自动备份 ----
    /// <summary>每天第一次运行时自动备份一次数据库。</summary>
    public bool AutoBackupEnabled { get; set; } = true;

    /// <summary>自动备份保留的份数（手动备份不计入、也不会被清理）。</summary>
    public int AutoBackupKeep { get; set; } = 14;

    /// <summary>自动备份同时复制一份到这个文件夹（第二备份位置），null 表示不复制。</summary>
    public string? AutoBackupMirrorFolder { get; set; }

    // ---- 同步到笔记文件夹 ----
    public bool NotesSyncEnabled { get; set; }

    /// <summary>笔记文件夹（例如 Obsidian 库里的一个子文件夹）。</summary>
    public string? NotesSyncFolder { get; set; }

    /// <summary>用户确认过"放在同步目录也继续使用"的数据目录。</summary>
    public string? SyncWarningAcceptedFor { get; set; }

    public bool TrayTipShown { get; set; }

    /// <summary>看过（或跳过了）首次使用引导。</summary>
    public bool OnboardingDone { get; set; }

    /// <summary>
    /// 正文格式规则的版本：2.1 加了标题、斜体、删除线（版本 2）。小于 2 时打开摘录库会检查旧摘录里
    /// 显示会变的（例如原来的 "# " 开头、*星号*），让用户选择保持原样还是按新规则显示。
    /// </summary>
    public int MarkupRulesVersion { get; set; }

    public const int CurrentMarkupRules = 2;

    // ---- 整理文本 ----
    /// <summary>截图识字的结果自动"整理文本"（合并断行、去多余空格、统一标点）。</summary>
    public bool OcrAutoTidy { get; set; } = true;

    // ---- 带出处复制 ----
    /// <summary>快速搜索 Alt+Enter 带出处复制的格式："text"（正文 + ——《标题》链接）或 "markdown"（引用块）。</summary>
    public string CitationStyle { get; set; } = "text";

    // ---- 回顾 ----
    /// <summary>在概览里显示"今日回顾"（随机几条一周以前的摘录）。</summary>
    public bool ReviewEnabled { get; set; } = true;

    /// <summary>用户点了关闭的那一天（yyyy-MM-dd），当天不再显示。</summary>
    public string? ReviewHiddenDate { get; set; }

    // ---- 摘录库首页、回收站 ----
    /// <summary>打开摘录库时先显示什么："overview"（概览）或 "all"（全部摘录）。</summary>
    public string LibraryHome { get; set; } = "all";

    /// <summary>回收站里删除超过 30 天的摘录自动彻底删除（在每天的自动备份之后做，备份里还留着）。</summary>
    public bool TrashAutoPurge { get; set; }

    public const int TrashKeepDays = 30;

    // ---- 划词工具条 ----
    public bool ToolbarEnabled { get; set; } = true;
    public bool ToolbarOnDrag { get; set; } = true;
    public bool ToolbarOnDoubleClick { get; set; } = true;

    /// <summary>松开鼠标后等多久再弹出（毫秒），避免在连续操作中频繁闪现。</summary>
    public int ToolbarDelayMs { get; set; } = 150;

    /// <summary>没有操作时多久自动消失（秒）。</summary>
    public int ToolbarAutoHideSeconds { get; set; } = 4;

    public bool ToolbarSkipFullscreen { get; set; } = true;

    /// <summary>
    /// 工具条上显示的按钮和顺序：save（保存）、inbox（存入收件箱）、star（存入并加星标）、category（存到…）、
    /// append（追加到上条，只在能追加时出现）、copy（复制）、search（搜库）。
    /// </summary>
    public List<string> ToolbarButtons { get; set; } = ["save", "inbox", "append", "copy", "search"];

    /// <summary>工具条只显示图标（文字在鼠标悬停时显示），宽度减半。</summary>
    public bool ToolbarIconOnly { get; set; }

    /// <summary>工具条按钮的全部种类（设置页按这个顺序列出）。</summary>
    public static readonly string[] AllToolbarButtons = ["save", "inbox", "star", "category", "append", "copy", "search", "translate"];

    public TranslationSettings Translation { get; set; } = new();

    /// <summary>不弹出工具条的程序（进程名，不含 .exe）。默认排除远程桌面，因为里面的文字取不到。</summary>
    public List<string> ToolbarExcludedProcesses { get; set; } = ["mstsc", "vmconnect"];

    public bool IsToolbarExcluded(string processName) =>
        processName.Length > 0 && ToolbarExcludedProcesses.Any(p =>
            string.Equals(p.Trim().Replace(".exe", "", StringComparison.OrdinalIgnoreCase), processName, StringComparison.OrdinalIgnoreCase));

    /// <summary>阅读字号限制在 14–20，行距在 1.4–2.2，防止手改设置文件后界面错乱。</summary>
    public void Normalize()
    {
        ReadingFontSize = Math.Clamp(double.IsFinite(ReadingFontSize) ? ReadingFontSize : 15.5, 14, 20);
        ReadingLineSpacing = Math.Clamp(double.IsFinite(ReadingLineSpacing) ? ReadingLineSpacing : 1.8, 1.4, 2.2);
        LibrarySidebarWidth = Math.Clamp(double.IsFinite(LibrarySidebarWidth) ? LibrarySidebarWidth : 216, 180, 360);
        LibraryListWidth = Math.Clamp(double.IsFinite(LibraryListWidth) ? LibraryListWidth : 336, 300, 640);
        if (Theme is not ("system" or "light" or "dark")) Theme = "system";
        if (ListDensity is not ("comfortable" or "compact")) ListDensity = "comfortable";
        if (LibraryHome is not ("overview" or "all")) LibraryHome = "all";
        ToolbarButtons = (ToolbarButtons ?? []).Where(AllToolbarButtons.Contains).Distinct().ToList();
        if (ToolbarButtons.Count == 0) ToolbarButtons = ["save", "inbox", "append", "copy", "search"];
        Translation ??= new();
    }

    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path, Encoding.UTF8)) ?? new AppSettings();
                settings.Normalize();
                return settings;
            }
        }
        catch (JsonException) { }
        catch (IOException) { }
        return new AppSettings();
    }

    /// <summary>先写独立临时文件再替换，避免写到一半断电或并发写配置时损坏设置文件。</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
            throw;
        }
    }
}
