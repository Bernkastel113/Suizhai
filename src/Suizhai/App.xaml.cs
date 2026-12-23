using System.Windows;
using System.Windows.Threading;
using Suizhai.Capture;
using Suizhai.Hotkeys;
using Suizhai.Startup;
using Suizhai.Ui;

namespace Suizhai;

/// <summary>
/// 程序入口：单实例、打开数据、注册快捷键和托盘，然后把各项工作交给对应的服务——
/// 提取与保存（<see cref="CaptureCoordinator"/>）、自动备份（<see cref="BackupScheduler"/>）、
/// 笔记同步（<see cref="NotesSyncService"/>）。这里只负责组装和打开窗口。
/// </summary>
public partial class App : Application
{
    public const int CaptureHotkeyId = 1;
    public const int LibraryHotkeyId = 2;
    public const int SearchHotkeyId = 3;
    public const int OcrHotkeyId = 4;
    public static readonly int[] HotkeyIds = [CaptureHotkeyId, LibraryHotkeyId, SearchHotkeyId, OcrHotkeyId];

    SingleInstance? _instance;
    TrayIcon? _tray;
    CaptureCoordinator? _capture;
    LibraryWindow? _libraryWindow;
    SearchPopup? _searchPopup;
    string? _customDataArg;
    bool _startupCompleted;
    int _handlingCrash;
    int _crashCount;

    public static new App Current => (App)Application.Current;
    public bool IsExiting { get; private set; }
    public bool IsApplyingUpdate { get; internal set; }
    public AppServices Services { get; private set; } = null!;
    public HotkeyManager Hotkeys { get; private set; } = null!;
    public NotesSyncService? NotesSync { get; private set; }
    public BackupScheduler Backups { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var waitPidArg = Array.IndexOf(e.Args, "--wait-pid");
        var waitPid = waitPidArg >= 0 && waitPidArg + 1 < e.Args.Length && int.TryParse(e.Args[waitPidArg + 1], out var parsedPid)
            ? parsedPid : 0;
        var updatedFromArg = Array.IndexOf(e.Args, "--updated-from");
        Core.Update.AppVersion? updatedFrom = updatedFromArg >= 0 && updatedFromArg + 1 < e.Args.Length
            && Core.Update.AppVersion.TryParse(e.Args[updatedFromArg + 1], out var parsedFrom)
            ? parsedFrom : null;
        var dataArgIdx = Array.IndexOf(e.Args, "--data");
        if (dataArgIdx >= 0 && dataArgIdx + 1 < e.Args.Length) _customDataArg = Path.GetFullPath(e.Args[dataArgIdx + 1]);

        // 单实例：已有实例在运行时，通知它打开摘录库，然后退出；更新重启时先等旧进程释放互斥锁
#if DEBUG
        var isPreview = e.Args.Contains("--preview");
        _instance = isPreview
            ? SingleInstance.TryAcquirePreview(DataBootstrap.ResolveDirectory(e.Args))
            : waitPid > 0 ? SingleInstance.TryAcquireAfterWait(waitPid) : SingleInstance.TryAcquire();
#else
        _instance = waitPid > 0 ? SingleInstance.TryAcquireAfterWait(waitPid) : SingleInstance.TryAcquire();
#endif
        if (_instance is null)
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        SessionEnding += OnSessionEnding;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => WindowHelper.ApplyCaptionColor((Window)sender)));

        if (DataBootstrap.Open(DataBootstrap.ResolveDirectory(e.Args)) is not { } services)
        {
            Shutdown();
            return;
        }
        Services = services;
        // 配色、阅读字体等外观设置：在创建任何窗口之前应用
        ThemeService.ApplyAppearance(Services.Settings);
        // 标签输入框的补全候选：已有的标签，按使用次数
        TagInput.Suggestions = Services.Excerpts.TagCounts;
        // 列表缩略图、详情里的图片从附件文件夹读
        ThumbnailConverter.Folder = Services.Attachments.Directory;
        _instance.ListenForActivation(() => Dispatcher.BeginInvoke(() =>
        {
            if (!IsExiting) ShowLibrary();
        }));

        // 调试用 --preview：只看界面，不注册全局快捷键、不监听鼠标、不跑后台任务，避免和正在使用的正式版冲突
        var previewOnly = false;
#if DEBUG
        previewOnly = isPreview;
#endif
#if DEBUG || PERF
        if (e.Args.Contains("--debug-perf")) previewOnly = true;
#endif
        Hotkeys = new HotkeyManager();
        Hotkeys.Pressed += OnHotkey;
        var conflicts = previewOnly ? [] : RegisterHotkeysFromSettings();

        _tray = new TrayIcon(ShowLibrary, ToggleSearch, () => SafeFireAndForget(ScreenOcrAsync(), "ocr"), () => _capture?.ShowQuickCapture(null), () => ShowSettings(), ExitApp,
            () => Services.Settings.ToolbarEnabled, SetToolbarEnabled);

        _capture = new CaptureCoordinator(Services, Dispatcher, () => Hotkeys.Get(CaptureHotkeyId),
            hideOverlays: () => _searchPopup?.Dismiss(),
            searchInLibrary: text =>
            {
                ShowLibrary();
                if (text is not null) _libraryWindow!.SearchFor(text);
            },
            showTip: (title, text) => _tray?.ShowTip(title, text));
        if (!previewOnly) _capture.ApplyToolbarSettings();

        if (!previewOnly && !e.Args.Contains("--data"))
        {
            try { SystemIntegration.RefreshAutoStartPath(); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        }

        // 同步到笔记文件夹：数据变动后自动同步；启动后补一次
        NotesSync = new NotesSyncService(Services, Dispatcher);
        Backups = new BackupScheduler(Services, Dispatcher);
        if (!previewOnly)
        {
            NotesSync.RunAfterStartup(TimeSpan.FromSeconds(8));
            Backups.Start();
        }

        _startupCompleted = true;
        Services.Log.Event("app", $"started version={typeof(App).Assembly.GetName().Version}");

        if (!previewOnly)
        {
            var legacyUpdatesDir = Path.Combine(Services.DataDirectory, "updates");
            var tempUpdatesDir = Update.UpdateService.DefaultUpdatesRoot;
            SafeFireAndForget(Task.Run(async () =>
            {
                // 只清理早于 10 分钟的遗留下载目录，避免与刚启动就发起的新下载竞争
                var minAge = TimeSpan.FromMinutes(10);
                Core.Update.UpdatePackage.CleanupOldFiles(AppContext.BaseDirectory, tempUpdatesDir, minAge);
                Core.Update.UpdatePackage.CleanupOldFiles(AppContext.BaseDirectory, legacyUpdatesDir, minAge);
                if (waitPid > 0)
                {
                    int[] delays = [800, 1500, 2000, 2500, 3000];
                    foreach (var delay in delays)
                    {
                        if (Core.Update.UpdatePackage.CleanupExecutableArtifacts(AppContext.BaseDirectory)) break;
                        await Task.Delay(delay);
                    }
                }
            }), "update-cleanup");
            if (updatedFrom is { } fromVer)
            {
                var currentVer = Update.UpdateService.ReadCurrentVersion();
                Services.Log.Event("update", $"completed from={fromVer} to={currentVer}");
                _tray?.ShowTip($"随摘已更新至 v{currentVer}", $"已从 v{fromVer} 完成更新，原有数据全部保留。");
            }
        }

#if DEBUG || PERF
        // 性能回归：--debug-perf 结果文件（见 App.Perf.cs）
        var perf = Array.IndexOf(e.Args, "--debug-perf");
        if (perf >= 0 && perf + 1 < e.Args.Length)
        {
            RunPerf(e.Args[perf + 1]);
            return;
        }
#endif
#if DEBUG
        if (HandleDebugArgs(e.Args)) return;
#endif
        if (!e.Args.Contains("--tray")) ShowLibrary();
        // 新用户（还没有任何摘录）第一次打开：显示使用引导，快捷键冲突也在引导里提示
        if (!Services.Settings.OnboardingDone && Services.Categories.TotalCount() == 0 && !e.Args.Contains("--tray"))
        {
            ShowOnboarding(conflicts);
            return;
        }
        if (conflicts.Count > 0)
        {
            MessageBox.Show(
                $"以下快捷键注册失败，可能已被其他程序占用：\n\n{string.Join("\n", conflicts)}\n\n请在“设置”中换一个组合。",
                "随摘", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------- 快捷键 ----------

    /// <summary>按设置注册全部快捷键，返回注册失败的描述。</summary>
    public List<string> RegisterHotkeysFromSettings()
    {
        if (Services is null || Hotkeys is null) return [];
        var failed = new List<string>();
        foreach (var (id, text, name, fallback) in new[]
                 {
                     (CaptureHotkeyId, Services.Settings.CaptureHotkey, "快速保存", "Ctrl+Alt+S"),
                     (LibraryHotkeyId, Services.Settings.LibraryHotkey, "打开摘录库", "Ctrl+Alt+K"),
                     (SearchHotkeyId, Services.Settings.SearchHotkey, "快速搜索", "Ctrl+Alt+F"),
                     (OcrHotkeyId, Services.Settings.OcrHotkey, "截图识字", "Ctrl+Alt+O"),
                 })
        {
            var hotkey = Hotkey.Parse(text) ?? Hotkey.Parse(fallback)!;
            if (Hotkeys.Register(id, hotkey) != 0) failed.Add($"{name}：{hotkey}");
        }
        return failed;
    }

    void OnHotkey(int id)
    {
        if (IsExiting) return;
        if (id == CaptureHotkeyId && _capture is not null) SafeFireAndForget(_capture.CaptureFromForegroundAsync(), "capture");
        else if (id == LibraryHotkeyId) ShowLibrary();
        else if (id == SearchHotkeyId) ToggleSearch();
        else if (id == OcrHotkeyId) SafeFireAndForget(ScreenOcrAsync(), "ocr");
    }

    internal void SafeFireAndForget(Task task, string tag)
    {
        _ = task.ContinueWith(t =>
        {
            if (t.Exception?.GetBaseException() is { } ex) LogException(tag, ex);
        }, TaskContinuationOptions.OnlyOnFaulted);
    }

    // ---------- 窗口 ----------

    /// <summary>截图识字（托盘菜单、快捷键）。</summary>
    public Task ScreenOcrAsync() => _capture?.ScreenOcrAsync() ?? Task.CompletedTask;

    /// <summary>打开快速搜索浮窗；已经打开时再按一次关闭。</summary>
    public void ToggleSearch()
    {
        _searchPopup ??= new SearchPopup(Services);
        if (_searchPopup.IsVisible) { _searchPopup.Dismiss(); return; }
        _capture?.Toolbar.HideNow();
        _searchPopup.ShowFor(SourceWindow.FromForeground());
    }

    /// <summary>从快速搜索或快速保存打开摘录库中的指定摘录。</summary>
    public void OpenInLibrary(long id, string query)
    {
        ShowLibrary();
        _libraryWindow!.ShowExcerpt(id, query);
    }

    public void ShowLibrary()
    {
        var first = _libraryWindow is null;
        _libraryWindow ??= new LibraryWindow(Services);
        if (!_libraryWindow.IsVisible)
        {
            if (first && _libraryWindow.TryRestoreBounds())
            {
                // 回到上次关闭时的位置和大小；那块显示器已经拔掉、或者窗口大半在屏幕外，就放到活动窗口所在的显示器上
                _libraryWindow.Show();
                if (_libraryWindow.WindowState == WindowState.Normal && WindowHelper.IsMostlyOffscreen(_libraryWindow))
                {
                    WindowHelper.PlaceOnMonitorOf(_libraryWindow, Native.NativeMethods.GetForegroundWindow());
                    WindowHelper.FitAndCenter(_libraryWindow);
                }
            }
            else if (first)
            {
                // 第一次使用：放到当前活动窗口所在的显示器上
                if (_libraryWindow.WindowState != WindowState.Maximized)
                    WindowHelper.PlaceOnMonitorOf(_libraryWindow, Native.NativeMethods.GetForegroundWindow());
                _libraryWindow.Show();
                if (_libraryWindow.WindowState == WindowState.Normal) WindowHelper.FitAndCenter(_libraryWindow);
            }
            else
            {
                // 从托盘再次打开：留在上次的位置
                _libraryWindow.Show();
            }
        }
        if (_libraryWindow.WindowState == WindowState.Minimized) _libraryWindow.WindowState = WindowState.Normal;
        WindowHelper.ForceForeground(_libraryWindow);
    }

    OnboardingWindow? _onboarding;

    /// <summary>打开使用引导（第一次启动、或者在"设置 → 关于"里点"重新查看"）。</summary>
    public void ShowOnboarding(IReadOnlyList<string>? conflicts = null)
    {
        if (_onboarding is null)
        {
            _onboarding = new OnboardingWindow(Services, conflicts ?? []);
            if (_capture is not null) _capture.OwnSelection = () => _onboarding?.SelectedSample;
            _onboarding.Closed += (_, _) =>
            {
                _onboarding = null;
                if (_capture is not null) _capture.OwnSelection = null;
            };
            _onboarding.Show();
        }
        WindowHelper.ForceForeground(_onboarding);
    }

    SettingsWindow? _settingsWindow;

    /// <summary>打开设置（不是模态窗口，改动立即生效）；已经开着就提到前面。</summary>
    public void ShowSettings(Library.SettingsPage? page = null) => ShowSettings(page is { } p ? (int)p : (int?)null);

    /// <summary>打开设置（不是模态窗口，改动立即生效）；已经开着就提到前面。page 是要显示的页面序号。</summary>
    public void ShowSettings(int? page)
    {
        if (_settingsWindow is null)
        {
            var owner = _libraryWindow is { IsVisible: true } ? _libraryWindow : null;
            _settingsWindow = new SettingsWindow(Services) { Owner = owner, ShowInTaskbar = owner is null };
            if (owner is null) _settingsWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        if (page is { } p) _settingsWindow.ShowPage(p);
        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        WindowHelper.ForceForeground(_settingsWindow);
    }

    internal void ShowTranslationSettings() => ShowSettings(Library.SettingsPage.Translation);

    // ---------- 划词工具条 ----------

    public void ApplyToolbarSettings() => _capture?.ApplyToolbarSettings();

    void SetToolbarEnabled(bool enabled)
    {
        Services.Settings.ToolbarEnabled = enabled;
        TrySaveSettings();
        ApplyToolbarSettings();
    }

    // ---------- 其他 ----------

    /// <summary>第一次把窗口关到托盘时提示一下程序还在运行。</summary>
    public void ShowTrayTipOnce()
    {
        if (Services.Settings.TrayTipShown) return;
        Services.Settings.TrayTipShown = true;
        TrySaveSettings();
        var capture = Hotkeys.Get(CaptureHotkeyId)?.ToString() ?? Services.Settings.CaptureHotkey;
        _tray?.ShowTip("随摘仍在后台运行", $"可以从托盘图标重新打开。选中文字后按 {capture} 保存。");
    }

    /// <summary>保存设置文件；失败（磁盘满、没有权限）时只记日志，返回 false。</summary>
    public bool TrySaveSettings()
    {
        if (Services is null) return false;
        try
        {
            Services.SaveSettings();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Services.Log.Event("settings", "save failed " + ex.GetType().Name);
            return false;
        }
    }

    public void ExitApp()
    {
        if (IsApplyingUpdate)
        {
            MessageBox.Show("正在应用版本更新，请稍候片刻，完成后将自动重启。", "随摘 · 版本更新",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!ConfirmExitWithUnsavedCheck()) return;
        if (_libraryWindow is { IsVisible: true }) _libraryWindow.SaveLayout();
        IsExiting = true;
        Shutdown();
    }

    /// <summary>更新重启前复用与退出一致的未保存内容确认，避免丢失正在编辑的摘录。</summary>
    internal bool ConfirmExitWithUnsavedCheck()
    {
        if (_capture?.HasUnsavedContent == true)
        {
            WindowHelper.ForceForeground(_capture.QuickWindow);
            if (MessageBox.Show(_capture.QuickWindow, "快速保存窗口里还有未保存的内容，确定继续吗？", "随摘",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
        }
        return _libraryWindow?.ConfirmDiscardChanges() != false;
    }

    internal IReadOnlyList<string> BuildUpdateRelaunchArgs(string oldVersion)
    {
        var args = new List<string> { "--wait-pid", Environment.ProcessId.ToString(), "--updated-from", oldVersion };
        if (_customDataArg is not null)
        {
            args.Add("--data");
            args.Add(_customDataArg);
        }
        return args;
    }

    internal void BeginUpdateExit()
    {
        if (_libraryWindow is { IsVisible: true }) _libraryWindow.SaveLayout();
        IsExiting = true;
        Shutdown();
    }

    void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        IsExiting = true;
        if (_libraryWindow is { IsVisible: true }) _libraryWindow.SaveLayout();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsExiting = true;
        SessionEnding -= OnSessionEnding;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        // 先停止后台任务、钩子、托盘、全局热键与数据库句柄，最后再释放单实例互斥量，避免新实例过早撞上未注销的热键与文件锁
        NotesSync?.Dispose();
        Backups?.Dispose();
        _capture?.Dispose();
        _tray?.Dispose();
        Hotkeys?.Dispose();
        Services?.Log.Event("app", "exit");
        Services?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }

    void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex) LogException("domain-crash", ex);
    }

    void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogException("task-crash", e.Exception.GetBaseException());
        e.SetObserved();
    }

    void LogException(string category, Exception ex)
    {
        try
        {
            // 严守隐私底线：仅记录异常类型、内部异常类型与方法帧，绝不记录消息正文或路径
            var trace = new System.Diagnostics.StackTrace(ex, fNeedFileInfo: false);
            var frames = string.Join(" <- ", trace.GetFrames().Take(5)
                .Select(f => f.GetMethod() is { } m ? $"{m.DeclaringType?.Name}.{m.Name}" : "?"));
            var inner = ex.InnerException is { } ie ? $" inner={ie.GetType().FullName}" : "";
            Services?.Log.Event(category, $"{ex.GetType().FullName}{inner} at {frames}");
        }
        catch { }
    }

    void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogException("crash", e.Exception);
        var fatal = !_startupCompleted || e.Exception is OutOfMemoryException or StackOverflowException || Interlocked.Increment(ref _crashCount) >= 5;
        if (Interlocked.Exchange(ref _handlingCrash, 1) == 1)
        {
            if (fatal) { IsExiting = true; Shutdown(1); }
            e.Handled = !fatal;
            return;
        }
        try
        {
            if (fatal)
            {
                MessageBox.Show("随摘遇到无法恢复的错误，即将退出。可在重新启动后查看诊断日志。", "随摘", MessageBoxButton.OK, MessageBoxImage.Error);
                IsExiting = true;
                e.Handled = true;
                Shutdown(1);
                return;
            }
            MessageBox.Show($"发生了未预料的错误：\n\n{e.Exception.Message}", "随摘", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }
        finally
        {
            Interlocked.Exchange(ref _handlingCrash, 0);
        }
    }
}
