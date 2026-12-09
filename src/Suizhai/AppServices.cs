using Suizhai.Capture;
using Suizhai.Core.Diagnostics;
using Suizhai.Core.Settings;
using Suizhai.Core.Storage;

namespace Suizhai;

/// <summary>程序运行期间共用的服务。</summary>
public sealed class AppServices : IDisposable
{
    public string DataDirectory { get; }
    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public AppSettings Settings { get; }
    public Database Database { get; }
    public ExcerptStore Excerpts { get; }
    public CategoryStore Categories { get; }
    public SavedViewStore SavedViews { get; }
    public MaterialListStore MaterialLists { get; }
    public SourceMemoryStore SourceMemory { get; }
    public ReviewStore Reviews { get; }
    public LinkStore Links { get; }
    public AttachmentStore Attachments { get; }
    public BackupService Backup { get; }
    public DiagnosticLog Log { get; }
    public CaptureService Capture { get; }

    /// <summary>后台维护（自动备份、孤儿附件清理、笔记同步、恢复备份）共用互斥锁，避免并发冲突或误删恢复中的附件。</summary>
    public SemaphoreSlim MaintenanceGate { get; } = new(1, 1);

    /// <summary>摘录或分类有变动（新增、修改、恢复备份等），打开的窗口据此刷新。</summary>
    public event Action? DataChanged;

    public AppServices(string dataDirectory, AppSettings settings)
    {
        DataDirectory = dataDirectory;
        Settings = settings;
        Log = new DiagnosticLog(Path.Combine(dataDirectory, "logs"));
        Database = new Database(Path.Combine(dataDirectory, "suizhai.db"));
        // 升级数据库结构前先在 backups 里留一份升级前的副本（升级后旧版程序打不开）
        Database.Initialize(backupBeforeUpgrade: Path.Combine(dataDirectory, "backups"));
        Excerpts = new ExcerptStore(Database);
        Categories = new CategoryStore(Database);
        SavedViews = new SavedViewStore(Database);
        MaterialLists = new MaterialListStore(Database);
        SourceMemory = new SourceMemoryStore(Database);
        Reviews = new ReviewStore(Database);
        Links = new LinkStore(Database);
        Attachments = new AttachmentStore(Database, Path.Combine(dataDirectory, "attachments"));
        Backup = new BackupService(Database, Path.Combine(dataDirectory, "backups"), Attachments.Directory);
        Capture = new CaptureService(Log);
    }

    public void SaveSettings() => Settings.Save(SettingsPath);

    public void NotifyDataChanged() => DataChanged?.Invoke();

    /// <summary>设置改了（设置窗口里的改动立即生效），打开的窗口据此更新。</summary>
    public event Action? SettingsChanged;

    public void NotifySettingsChanged() => SettingsChanged?.Invoke();

    public void Dispose()
    {
        Capture.Dispose();
        Database.ReleaseFileHandles();
    }
}
