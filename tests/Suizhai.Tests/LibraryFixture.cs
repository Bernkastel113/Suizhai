using Suizhai.Core;
using Suizhai.Core.Settings;
using Suizhai.Core.Storage;
using Suizhai.Library;

namespace Suizhai.Tests;

/// <summary>假的对话框：按预先设定的回答应答，并记下被问了什么。</summary>
public sealed class FakeUi : ILibraryUi
{
    /// <summary>没能自动保存时，是否放弃修改。</summary>
    public bool DiscardAnswer { get; set; }
    public bool ConfirmAnswer { get; set; } = true;
    public string? TextAnswer { get; set; }
    public int DiscardQuestions { get; private set; }
    public string? LastDiscardReason { get; private set; }
    public List<string> Messages { get; } = [];
    public string? Clipboard { get; private set; }

    public bool AskDiscardUnsaved(string reason)
    {
        DiscardQuestions++;
        LastDiscardReason = reason;
        return DiscardAnswer;
    }

    public bool Confirm(string title, string message, DialogIcon icon, bool defaultOk)
    {
        Messages.Add(message);
        return ConfirmAnswer;
    }

    public bool AskYesNo(string title, string message, DialogIcon icon) => false;
    public void Inform(string title, string message, DialogIcon icon) => Messages.Add(message);
    public string? AskText(string title, string label, string initial = "", bool allowEmpty = false) => TextAnswer;
    public SourceGroup? PickSource(SourceGroup from, IReadOnlyList<SourceGroup> all) => null;
    public string? PickFolder(string title) => null;
    public void RevealInExplorer(string path) { }

    public bool SetClipboard(string text)
    {
        Clipboard = text;
        return true;
    }

    public string? OpenUrl(Uri uri) => null;
    public SettingsPage? OpenedSettingsPage { get; private set; }
    public string? Theme { get; private set; }
    public void OpenSettings(SettingsPage? page = null) => OpenedSettingsPage = page;
    public void SetTheme(string theme) => Theme = theme;
    public void SaveSettings() { }

    /// <summary>"关联摘录"选择窗口的回答。</summary>
    public long? PickedExcerpt { get; set; }
    public long? PickExcerpt(string title, long? exclude) => PickedExcerpt;
    public string? ShownImage { get; private set; }
    public void ShowImage(string path, string title) => ShownImage = path;
    public IReadOnlyList<long>? ImportAnswer { get; set; }
    public IReadOnlyList<long>? Import(long defaultCategory) => ImportAnswer;
}

/// <summary>每个测试一个临时数据目录、一个摘录库视图模型；结束后删除。</summary>
public sealed class LibraryFixture : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "suizhai-ui-tests", Guid.NewGuid().ToString("N"));
    public AppServices Services { get; }
    public FakeUi Ui { get; } = new();
    public LibraryViewModel Vm { get; private set; } = null!;

    /// <summary>视图收到的选中项（模拟列表的选择）。</summary>
    public IReadOnlyList<long> ViewSelection { get; private set; } = [];

    /// <param name="home">打开摘录库时的首页。大多数测试针对列表，默认从"全部"开始。</param>
    public LibraryFixture(string home = "all")
    {
        Directory.CreateDirectory(Dir);
        Services = new AppServices(Dir, new AppSettings { LibraryHome = home });
    }

    readonly SynchronizationContext? _previousSyncContext = SynchronizationContext.Current;
    bool _syncContextCleared;

    /// <summary>放好数据后再创建视图模型（创建时会读一遍数据）。</summary>
    public LibraryViewModel Open()
    {
        // 没有界面线程：Post 立即执行，便于断言
        SynchronizationContext.SetSynchronizationContext(null);
        _syncContextCleared = true;
        Vm = new LibraryViewModel(Services, Ui);
        Vm.SelectionApplied += ids => ViewSelection = ids;
        return Vm;
    }

    public long Add(string body, long category = CategoryStore.InboxId, string tags = "", string title = "", string process = "test") =>
        Services.Excerpts.Add(new ExcerptDraft
        {
            Body = body,
            CategoryId = category,
            Tags = TextUtil.ParseTags(tags),
            Source = new ExcerptSource { App = "测试", Process = process, Title = title },
        });

    /// <summary>模拟用户在列表里点选。</summary>
    public bool Click(params long[] ids)
    {
        var ok = Vm.OnViewSelectionChanged(ids);
        if (ok) ViewSelection = ids;
        return ok;
    }

    public NavItem Nav(NavKind kind, string? name = null) =>
        Vm.NavItems.First(n => n.Kind == kind && (name is null || n.Name == name));

    public void Dispose()
    {
        Vm?.Dispose();
        if (_syncContextCleared) SynchronizationContext.SetSynchronizationContext(_previousSyncContext);
        Services.Dispose();
        try { Directory.Delete(Dir, true); } catch (IOException) { }
    }
}
