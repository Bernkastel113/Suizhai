using System.Windows;
using System.Windows.Threading;
using Suizhai.Core;
using Suizhai.Core.Storage;
using Suizhai.Hotkeys;
using Suizhai.Selection;
using Suizhai.Translation;
using Suizhai.Ui;

namespace Suizhai.Capture;

/// <summary>
/// "取到文字 → 确认窗口或直接保存"的几条路径：快捷键提取、截图识字、划词工具条。
/// 它们共用同一个确认窗口，同一时间只允许一次提取在进行。
/// </summary>
internal sealed class CaptureCoordinator : IDisposable
{
    /// <summary>最近一次从某个来源保存的摘录，用于"追加到上一条"。</summary>
    sealed record LastSaved(long Id, string Process, string Title, DateTime At);

    static readonly TimeSpan AppendWindow = TimeSpan.FromMinutes(10);

    readonly AppServices _services;
    readonly Func<Hotkey?> _captureHotkey;
    readonly Action _hideOverlays;
    readonly Action<string?> _searchInLibrary;
    readonly Action<string, string> _showTip;
    readonly SelectionWatcher _watcher;
    LastSaved? _lastSaved;
    bool _capturing;
    bool _snipping;
    TranslationWindow? _translationWindow;

    /// <summary>快速保存（确认）窗口，启动时预先创建，按快捷键时可以立刻显示。</summary>
    public QuickCaptureWindow QuickWindow { get; }

    public SelectionToolbar Toolbar { get; }

    /// <param name="captureHotkey">当前的"快速保存"快捷键：提取前要等它的按键松开。</param>
    /// <param name="hideOverlays">截图前收起随摘自己的浮层（快速搜索）。</param>
    /// <param name="searchInLibrary">打开摘录库；参数不为 null 时用它搜索。</param>
    /// <param name="showTip">托盘气泡提示（标题、正文）。</param>
    public CaptureCoordinator(AppServices services, Dispatcher dispatcher, Func<Hotkey?> captureHotkey,
        Action hideOverlays, Action<string?> searchInLibrary, Action<string, string> showTip)
    {
        _services = services;
        _captureHotkey = captureHotkey;
        _hideOverlays = hideOverlays;
        _searchInLibrary = searchInLibrary;
        _showTip = showTip;

        // 预先创建快速保存窗口并完成一次布局
        QuickWindow = new QuickCaptureWindow(services);
        QuickWindow.Saved += RememberSaved;
        QuickWindow.TranslateOcrAsync = (source, save) => ShowTranslationAsync(source, save, QuickWindow);
        QuickWindow.Prewarm();
        services.Capture.WarmUp();

        Toolbar = new SelectionToolbar();
        Toolbar.ActionInvoked += (action, categoryId) => App.Current.SafeFireAndForget(OnToolbarActionAsync(action, categoryId), "toolbar");
        Toolbar.AppendHint = src => AppendTargetFor(src) is null ? null : "接在刚才保存的那条摘录后面（同一个窗口、10 分钟内）";
        Toolbar.ButtonSettings = () => (services.Settings.ToolbarButtons, services.Settings.ToolbarIconOnly);
        Toolbar.CategoryChoices = CategoryChoices;
        _watcher = new SelectionWatcher(services, Toolbar, dispatcher)
        {
            IsSuspended = () => _capturing || _snipping || QuickWindow.IsVisible,
        };
    }

    public bool HasUnsavedContent => QuickWindow.HasUnsavedContent;

    /// <summary>随摘自己的窗口里选中的文字（使用引导打开时设置），按保存快捷键时用它。</summary>
    public Func<string?>? OwnSelection { get; set; }

    // ---------- 快捷键提取 ----------

    public async Task CaptureFromForegroundAsync()
    {
        // 连续触发：上一次还没结束，或确认窗口已经打开，就只把窗口提到前面
        if (_capturing) return;
        if (QuickWindow.IsVisible)
        {
            WindowHelper.ForceForeground(QuickWindow);
            return;
        }

        _capturing = true;
        try
        {
            var source = SourceWindow.FromForeground();
            // 在随摘自己的窗口里（使用引导的示例文字）：直接取那里选中的文字
            var result = source.IsOwnProcess && OwnSelection?.Invoke() is { Length: > 0 } own
                ? new CaptureResult { Status = CaptureStatus.Success, Method = "guide", Text = own, Source = source }
                : await _services.Capture.CaptureAsync(source, _captureHotkey()?.HeldKeys ?? []);
            QuickWindow.ShowFor(result);
        }
        finally
        {
            _capturing = false;
        }
    }

    /// <summary>不提取，直接打开空白的快速保存窗口（托盘"快速新建"）。</summary>
    public void ShowQuickCapture(SourceWindow? source)
    {
        if (QuickWindow.IsVisible) { WindowHelper.ForceForeground(QuickWindow); return; }
        QuickWindow.ShowFor(new CaptureResult { Status = CaptureStatus.OwnWindow, Source = source ?? new SourceWindow() });
    }

    // ---------- 截图识字 ----------

    /// <summary>框选屏幕区域，用系统自带的离线文字识别读出文字，然后打开确认窗口。</summary>
    public async Task ScreenOcrAsync()
    {
        if (_snipping || _capturing) return;
        if (QuickWindow.IsVisible)
        {
            WindowHelper.ForceForeground(QuickWindow);
            return;
        }
        _snipping = true;
        try
        {
            // 先收起随摘自己的浮层，再截屏
            Toolbar.HideNow();
            _hideOverlays();
            await Task.Delay(80);

            Ocr.ScreenSnipper.Snip? snip;
            try { snip = await Ocr.ScreenSnipper.SelectAsync(); }
            catch (Exception ex)
            {
                _services.Log.Event("ocr", "snip-error " + ex.GetType().Name);
                _showTip("截图识字无法启动", "截取屏幕画面失败，请重试或查看诊断日志。");
                return;
            }
            if (snip is null) return;
            await Task.Delay(30); // 等框选层关掉，再判断选区下面是哪个窗口
            var source = SourceWindow.FromPoint(snip.Center);

            Ocr.OcrService.Result ocr;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { ocr = await Ocr.OcrService.RecognizeAsync(snip.Image); }
            catch (Exception ex)
            {
                _services.Log.Event("ocr", "error " + ex.GetType().Name);
                ocr = new Ocr.OcrService.Result("", "", "文字识别失败：" + ex.Message);
            }
            _services.Log.Event("ocr", $"process={source.ProcessName} size={snip.Image.PixelWidth}x{snip.Image.PixelHeight} " +
                                       $"chars={ocr.Text.Length} ms={sw.ElapsedMilliseconds}");

            var result = ocr.Error is { } error
                ? new CaptureResult { Status = CaptureStatus.Failed, Method = "ocr", Source = source, MessageOverride = error, Image = snip.Image }
                : ocr.Text.Length == 0
                    ? new CaptureResult
                    {
                        Status = CaptureStatus.NoSelection, Method = "ocr", Source = source, Image = snip.Image,
                        MessageOverride = "框选的区域里没有识别到文字。可以只保存这张图片（已经勾选），或者在正文里写几句说明。",
                    }
                    : new CaptureResult
                    {
                        Status = CaptureStatus.Success, Method = "ocr", Source = source, Text = ocr.Text, Image = snip.Image,
                        Note = "这是截图识字的结果，可能有个别错字，请核对后再保存。要保留截图，勾选下面的“同时保存这张图片”。",
                    };
            QuickWindow.ShowFor(result);
        }
        finally
        {
            _snipping = false;
        }
    }

    // ---------- 划词工具条 ----------

    /// <summary>按设置启用或停用划词工具条。</summary>
    public void ApplyToolbarSettings()
    {
        if (!_watcher.ApplySettings())
            _showTip("划词工具条没有启动", "系统拒绝了鼠标监听，可能被安全软件拦截。快捷键仍然可以使用。");
    }

    /// <summary>"存到…"的分类：这个程序上次存的、最近用过的在前，然后是其他分类，收件箱放最后，最多 6 个。</summary>
    IReadOnlyList<(long Id, string Name)> CategoryChoices(SourceWindow source)
    {
        try
        {
            var categories = _services.Categories.List();
            var order = new List<long>();
            if (SourceMemoryStore.KeyFor(source.ProcessName, "") is { } key && _services.SourceMemory.Recall(key) is { } remembered) order.Add(remembered);
            order.AddRange(_services.Settings.RecentCategoryIds);
            order.AddRange(categories.Where(c => !c.IsInbox).Select(c => c.Id));
            order.Add(CategoryStore.InboxId);
            return order.Distinct().Select(id => categories.FirstOrDefault(c => c.Id == id)).OfType<Category>()
                .Take(6).Select(c => (c.Id, c.Name)).ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    async Task OnToolbarActionAsync(ToolbarAction action, long? categoryId)
    {
        var toolbar = Toolbar;
        if (_capturing || toolbar.Source is not { } source) return;

        // 工具条不抢焦点，原窗口应该还在前台；如果用户已经切走，就不要把复制键发给别的窗口
        if (Native.NativeMethods.GetForegroundWindow() != source.Hwnd)
        {
            toolbar.ShowMessage("原窗口已切换，请重新选择文字", error: true);
            return;
        }

        if (action == ToolbarAction.Save && QuickWindow.IsVisible)
        {
            toolbar.HideNow();
            WindowHelper.ForceForeground(QuickWindow);
            return;
        }

        if (action == ToolbarAction.Translate && !_services.Settings.Translation.Enabled)
        {
            toolbar.HideNow();
            App.Current.ShowTranslationSettings();
            return;
        }

        _capturing = true;
        toolbar.SetBusy(true);
        CaptureResult result;
        try
        {
            var prefetch = toolbar.Prefetch is { IsCompletedSuccessfully: true } p ? p.Result : null;
            result = await _services.Capture.CaptureAsync(source, [], prefetch);
        }
        catch (Exception ex)
        {
            _services.Log.Event("toolbar-capture-error", ex.GetType().Name);
            toolbar.ShowMessage("读取失败，请重试", error: true, 2500);
            return;
        }
        finally
        {
            _capturing = false;
            toolbar.SetBusy(false);
        }

        switch (action)
        {
            case ToolbarAction.Save:
                OpenQuickWindow(result);
                break;

            case ToolbarAction.Inbox:
                SaveDirectly(result, CategoryStore.InboxId, star: false);
                break;

            case ToolbarAction.Star:
                SaveDirectly(result, CategoryStore.InboxId, star: true);
                break;

            case ToolbarAction.Category when categoryId is { } target:
                SaveDirectly(result, target, star: false);
                break;

            case ToolbarAction.Append:
                AppendToLast(result);
                break;

            case ToolbarAction.Copy:
                if (result.Status != CaptureStatus.Success) { toolbar.ShowMessage(ShortReason(result), error: true, 2500); break; }
                try
                {
                    Clipboard.SetDataObject(result.Text, true);
                    toolbar.ShowMessage("已复制");
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    toolbar.ShowMessage("剪贴板正被其他程序占用", error: true);
                }
                break;

            case ToolbarAction.Search:
                toolbar.HideNow();
                _searchInLibrary(result.Status == CaptureStatus.Success ? SearchSnippet(result.Text) : null);
                break;

            case ToolbarAction.Translate:
                if (result.Status != CaptureStatus.Success)
                {
                    toolbar.ShowMessage(ShortReason(result), error: true, 2500);
                    break;
                }
                if (result.Text.Length > TranslationClient.MaxTextLength)
                {
                    toolbar.ShowMessage($"一次可翻译 {TranslationClient.MaxTextLength:N0} 字，请缩短选区。", error: true, 3000);
                    break;
                }
                toolbar.HideNow();
                await ShowTranslationAsync(result, translation =>
                {
                    if (QuickWindow.IsVisible) return "快速保存窗口里还有一份草稿。请先处理它，再保存这条双语摘录。";
                    QuickWindow.ShowFor(result, translation);
                    return null;
                });
                break;
        }
    }

    async Task ShowTranslationAsync(CaptureResult result, Func<string, string?> save, Window? owner = null)
    {
        _translationWindow?.Close();
        var window = new TranslationWindow(() => _services.Settings.Translation, result.Text, save);
        _translationWindow = window;
        if (owner is not null) window.Owner = owner;
        window.Closed += (_, _) => _translationWindow = null;
        WindowHelper.PlaceOnMonitorOf(window, result.Source.Hwnd);
        window.Show();
        WindowHelper.FitAndCenter(window, verticalRatio: 0.33);
        WindowHelper.ForceForeground(window);
        await window.TranslateAsync();
    }

    /// <summary>打开确认窗口；如果它已经开着（可能有未保存的内容），只把它提到前面，不覆盖。</summary>
    void OpenQuickWindow(CaptureResult result)
    {
        Toolbar.HideNow();
        if (QuickWindow.IsVisible) WindowHelper.ForceForeground(QuickWindow);
        else QuickWindow.ShowFor(result);
    }

    /// <summary>不弹窗直接保存（存入收件箱、存入并加星标、存到某个分类）。已经存过同样的内容就不重复保存。</summary>
    void SaveDirectly(CaptureResult result, long categoryId, bool star)
    {
        var toolbar = Toolbar;
        // 没取到文字或超过上限：打开确认窗口说明原因，可以手动粘贴或截断
        if (result.Status != CaptureStatus.Success || TextUtil.ExceedsLimit(result.Text))
        {
            OpenQuickWindow(result);
            return;
        }
        var text = result.Text;
        try
        {
            if (_services.Excerpts.FindDuplicate(text) is { } dup)
            {
                toolbar.ShowMessage($"已在「{dup.CategoryName}」中，没有重复保存", milliseconds: 2200);
                return;
            }
            var src = result.Source;
            var id = _services.Excerpts.Add(new ExcerptDraft
            {
                Body = text,
                CategoryId = categoryId,
                Source = new ExcerptSource
                {
                    App = src.AppName, Process = src.ProcessName, Title = src.Title, Url = result.Url,
                    CaptureMethod = result.Method + "+toolbar",
                },
            });
            if (star) _services.Excerpts.SetStarred(id, true);
            RememberSaved(id, src);
            if (categoryId != CategoryStore.InboxId && SourceMemoryStore.KeyFor(src.ProcessName, result.Url) is { } key)
            {
                // 选了分类：和确认窗口一样记下"这个网站存在这里"，也算最近用过
                if (_services.Settings.RememberSourceCategory) _services.SourceMemory.Remember(key, categoryId);
                var recent = _services.Settings.RecentCategoryIds;
                recent.Remove(categoryId);
                recent.Insert(0, categoryId);
                if (recent.Count > 3) recent.RemoveRange(3, recent.Count - 3);
                App.Current.TrySaveSettings();
            }
            _services.NotifyDataChanged();
            var name = categoryId == CategoryStore.InboxId ? "收件箱" : _services.Categories.List().FirstOrDefault(c => c.Id == categoryId)?.Name ?? "分类";
            toolbar.ShowMessage(star ? "已存入收件箱并加上星标" : $"已存入{(categoryId == CategoryStore.InboxId ? "" : "「")}{name}{(categoryId == CategoryStore.InboxId ? "" : "」")}");
        }
        catch (Exception ex)
        {
            _services.Log.Event("save-error", ex.GetType().Name);
            toolbar.ShowMessage("保存失败：" + ex.Message, error: true, 3500);
        }
    }

    // ---------- 追加到上一条 ----------

    void RememberSaved(long id, SourceWindow source)
    {
        if (source.Hwnd == IntPtr.Zero || source.IsOwnProcess) return;
        _lastSaved = new LastSaved(id, source.ProcessName, source.Title, DateTime.UtcNow);
    }

    /// <summary>同一个程序、同一个窗口标题（例如同一篇网页、同一个文档），并且在 10 分钟内保存过，才允许追加。</summary>
    LastSaved? AppendTargetFor(SourceWindow source) =>
        _lastSaved is { } last
        && DateTime.UtcNow - last.At < AppendWindow
        && string.Equals(last.Process, source.ProcessName, StringComparison.OrdinalIgnoreCase)
        && last.Title == source.Title
            ? last
            : null;

    void AppendToLast(CaptureResult result)
    {
        var toolbar = Toolbar;
        if (result.Status != CaptureStatus.Success) { toolbar.ShowMessage(ShortReason(result), error: true, 2500); return; }
        if (AppendTargetFor(result.Source) is not { } target)
        {
            toolbar.ShowMessage("距离上次保存已超过 10 分钟，请用“保存”", error: true, 2500);
            return;
        }
        try
        {
            var outcome = _services.Excerpts.AppendBody(target.Id, result.Text);
            switch (outcome.Outcome)
            {
                case AppendOutcome.Appended:
                    _lastSaved = target with { At = DateTime.UtcNow };
                    _services.NotifyDataChanged();
                    toolbar.ShowMessage($"已追加到上一条（{outcome.CategoryName}）", milliseconds: 2000);
                    break;
                case AppendOutcome.AlreadyContained:
                    toolbar.ShowMessage("上一条里已经有这段文字", milliseconds: 2000);
                    break;
                case AppendOutcome.Missing:
                    _lastSaved = null;
                    toolbar.ShowMessage("上一条已被删除，请用“保存”", error: true, 2500);
                    break;
                case AppendOutcome.TooLong:
                    toolbar.ShowMessage("追加后会超过 1 MB 上限", error: true, 2500);
                    break;
            }
        }
        catch (Exception ex)
        {
            _services.Log.Event("save-error", ex.GetType().Name);
            toolbar.ShowMessage("追加失败：" + ex.Message, error: true, 3500);
        }
    }

    static string ShortReason(CaptureResult result) => result.Status switch
    {
        CaptureStatus.NoSelection => "没有读取到选中的文字",
        CaptureStatus.NotText => "选中的内容不是文字",
        CaptureStatus.Elevated => "管理员权限窗口，无法读取",
        CaptureStatus.ClipboardBusy => "剪贴板正被占用，请稍后重试",
        CaptureStatus.Timeout => "读取超时",
        _ => "读取失败",
    };

    /// <summary>取选区的第一行作为搜索词，太长的截断。</summary>
    static string SearchSnippet(string text)
    {
        var line = TextUtil.NormalizeNewlines(text).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length > 30 ? line[..30] : line;
    }

    public void Dispose() => _watcher.Dispose();
}
