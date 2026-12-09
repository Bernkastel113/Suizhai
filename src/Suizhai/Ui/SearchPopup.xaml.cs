using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Suizhai.Capture;
using Suizhai.Core;
using Suizhai.Core.Export;
using static Suizhai.Native.NativeMethods;

namespace Suizhai.Ui;

/// <summary>
/// 快速搜索浮窗：按快捷键在屏幕中上方弹出，边打字边出结果。
/// Enter 复制，Shift+Enter 粘贴回按快捷键之前的窗口，Ctrl+Enter 在摘录库中打开；
/// 加上 Alt 时附带出处（来源标题和链接）。
/// </summary>
public partial class SearchPopup : Window
{
    sealed class ResultRow
    {
        public long Id { get; init; }
        public string Preview { get; init; } = "";
        public string Meta { get; init; } = "";
        public string Query { get; init; } = "";
        public bool Starred { get; init; }
        public Visibility StarVisibility => Starred ? Visibility.Visible : Visibility.Collapsed;
    }

    const int SearchLimit = 50;
    const int RecentLimit = 20;
    const int StarredLimit = 30;

    /// <summary>不输入时列表开头有几条星标。</summary>
    int _starredShown;

    readonly AppServices _services;
    readonly DispatcherTimer _searchTimer;
    readonly Action _onDataChanged;
    SourceWindow _source = new();
    bool _busy;

    public SearchPopup(AppServices services)
    {
        _services = services;
        InitializeComponent();
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); Refresh(); };
        _onDataChanged = () => Dispatcher.BeginInvoke(() => { if (IsVisible) Refresh(); });
        _services.DataChanged += _onDataChanged;
        Closed += (_, _) =>
        {
            _searchTimer.Stop();
            _services.DataChanged -= _onDataChanged;
        };
        PreviewBox.RefLabel = PreviewRefLabel;
        PreviewBox.OpenLink = url =>
        {
            if (ShellLaunch.OpenUrl(url) is { } err) ShowStatus($"无法打开链接：{err}");
        };
    }

    IntPtr Handle => new WindowInteropHelper(this).EnsureHandle();

    /// <summary>当前所在显示器的工作区；预览打开、关闭改变宽度后据此重新居中。</summary>
    RECT? _work;

    /// <summary>在 source 所在的显示器上打开。保留上一次的搜索词并全选，直接打字就会替换。</summary>
    public void ShowFor(SourceWindow source)
    {
        _source = source;
        _busy = false;
        ShowStatus(null);
        PreviewPanel.Visibility = _previewOpen ? Visibility.Visible : Visibility.Collapsed;
        SyncFilterPills();
        Refresh();

        // 先移到目标显示器，让窗口按那块屏幕的缩放比例布局，再放到工作区中上方
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        var monitor = source.Hwnd != IntPtr.Zero
            ? MonitorFromWindow(source.Hwnd, MONITOR_DEFAULTTONEAREST)
            : GetCursorPos(out var p) ? MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST) : IntPtr.Zero;
        _work = monitor != IntPtr.Zero && GetMonitorInfoW(monitor, ref info) ? info.rcWork : null;
        if (_work is { } work)
            SetWindowPos(Handle, IntPtr.Zero, work.Left, work.Top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        Show();
        CenterOnWork();

        WindowHelper.ForceForeground(this);
        QueryBox.Focus();
        QueryBox.SelectAll();
    }

    /// <summary>在工作区里水平居中、放在偏上的位置。</summary>
    void CenterOnWork()
    {
        UpdateLayout();
        if (_work is not { } work || !GetWindowRect(Handle, out var rect)) return;
        var w = rect.Right - rect.Left;
        var x = work.Left + Math.Max(0, (work.Right - work.Left - w) / 2);
        var y = work.Top + (int)((work.Bottom - work.Top) * 0.16);
        SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

#if DEBUG
    /// <summary>调试截图用：输入搜索词并打开全文预览，selectChars > 0 时在预览里选中开头几个字。</summary>
    public void DebugPreview(string query, int selectChars)
    {
        QueryBox.Text = query;
        _searchTimer.Stop();
        Refresh();
        SetPreview(true);
        if (selectChars > 0 && PreviewBox.Document.ContentStart.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Forward) is { } start)
        {
            var end = start;
            for (var i = 0; i < selectChars && end.GetNextInsertionPosition(System.Windows.Documents.LogicalDirection.Forward) is { } next; i++) end = next;
            PreviewBox.Selection.Select(start, end);
        }
    }
#endif

    // ---------- 全文预览 ----------

    /// <summary>预览是否打开；关掉浮窗再打开时保持上次的状态。</summary>
    bool _previewOpen;
    long? _previewId;

    void SetPreview(bool open)
    {
        if (_previewOpen == open) return;
        _previewOpen = open;
        PreviewPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PreviewHintRun.Text = open ? " 关闭预览" : " 预览全文";
        if (open) LoadPreview();
        else if (PreviewBox.IsKeyboardFocusWithin) QueryBox.Focus();
        CenterOnWork();
    }

    void OnResultSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_editing) FinishEdit();
        if (_previewOpen) LoadPreview();
    }

    // ---------- Ctrl+E：直接改正文 ----------

    /// <summary>预览框正在编辑（Ctrl+E 进入，再按 Ctrl+E 或 Esc 保存）。</summary>
    bool _editing;
    long? _editId;
    string _editOriginal = "";

    void BeginEdit()
    {
        if (ResultList.SelectedItem is not ResultRow row) return;
        SetPreview(true);
        LoadPreview();
        if (_previewId != row.Id) return;
        _editing = true;
        _editId = row.Id;
        _editOriginal = PreviewBox.Markdown;
        PreviewBox.SetHighlight("");
        PreviewBox.IsReadOnly = false;
        PreviewBox.FocusEnd();
        PreviewHint.Text = "正在编辑正文：改完按 Ctrl+E 或 Esc 保存（选中文字可以加粗、划重点，右键有更多格式）";
    }

    /// <summary>结束编辑，内容改了就保存（分类、标签、备注、链接不变）。</summary>
    void FinishEdit()
    {
        if (!_editing) return;
        _editing = false;
        PreviewBox.Flush();
        PreviewBox.IsReadOnly = true;
        var text = PreviewBox.Markdown;
        var id = _editId;
        _editId = null;
        if (id is not { } excerptId || text == _editOriginal)
        {
            UpdatePreviewHint();
            return;
        }
        try
        {
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("正文不能为空，没有保存。");
            if (_services.Excerpts.Get(excerptId) is not { DeletedAt: null } e) throw new InvalidOperationException("这条摘录已被删除。");
            _services.Excerpts.Update(excerptId, text, e.Note, e.CategoryId, e.Tags, e.SourceUrl);
            _services.Log.Event("search", "edited");
            _services.NotifyDataChanged();
            PreviewHint.Text = "已保存修改。";
        }
        catch (Exception ex)
        {
            PreviewBox.Markdown = _editOriginal;
            ShowStatus($"保存失败：{ex.Message}");
        }
        PreviewBox.SetHighlight(QueryBox.Text.Trim());
    }

    /// <summary>右边显示选中那条的完整正文，搜索词照样高亮，第一处命中不在眼前时滚过去。</summary>
    void LoadPreview()
    {
        if (ResultList.SelectedItem is not ResultRow row || _services.Excerpts.Get(row.Id) is not { DeletedAt: null } excerpt)
        {
            _previewId = null;
            PreviewBox.Markdown = "";
            PreviewTranslationBox.Text = "";
            PreviewTranslationCard.Visibility = Visibility.Collapsed;
            PreviewMeta.Text = "";
            PreviewHint.Text = "";
            return;
        }
        PreviewTranslationBox.Text = excerpt.Translation;
        PreviewTranslationCard.Visibility = excerpt.Translation.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_previewId == row.Id && PreviewBox.Markdown == excerpt.Body)
        {
            // 同一条，只是搜索词变了
            PreviewBox.SetHighlight(QueryBox.Text.Trim());
            return;
        }
        _previewId = row.Id;
        PreviewBox.Markdown = excerpt.Body;
        PreviewBox.ScrollToHome();
        var title = SourceNames.Clean(excerpt.SourceTitle, excerpt.SourceApp);
        PreviewMeta.Text = string.Join(" · ", new[] { title.Length > 0 ? title : excerpt.SourceApp, TextUtil.FormatWordCount(excerpt.Body) }
            .Where(s => s.Length > 0));
        UpdatePreviewHint();
        PreviewBox.SetHighlight(QueryBox.Text.Trim());
        PreviewBox.RevealFirstMatch();
    }

    /// <summary>预览里的 [[#编号]] 显示成被引用那条的开头。</summary>
    string? PreviewRefLabel(string raw)
    {
        if (!Core.Markup.ExcerptRefs.TryParse(raw, out var id, out var label)) return null;
        if (label.Length > 0) return label;
        return _services.Excerpts.Get(id) is { } e ? Core.TextUtil.Preview(Core.Markup.LiteMarkdown.ToPlainText(e.Body), 16) : $"#{id}（已删除）";
    }

    void OnPreviewSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (!_editing) UpdatePreviewHint();
    }

    void UpdatePreviewHint() =>
        PreviewHint.Text = PreviewBox.SelectedLength > 0
            ? $"已选中 {PreviewBox.SelectedLength:N0} 字：Enter、Shift+Enter、Alt+Enter 只用选中的部分"
            : "可以用鼠标选中一部分，只复制或粘贴这一部分。Ctrl+E 直接修改，Esc 回到搜索框";

    /// <summary>预览里选中的那部分（属于当前选中的结果时，写成 Markdown），没有选中返回 null。</summary>
    string? PreviewSelection(long id) =>
        _previewOpen && _previewId == id && PreviewBox.SelectedLength > 0 ? PreviewBox.SelectedMarkdown : null;

    /// <summary>关闭浮窗。returnFocus 为 true 时把焦点还给原来的窗口（按 Esc 时）。</summary>
    public void Dismiss(bool returnFocus = false)
    {
        FinishEdit();
        _searchTimer.Stop();
        if (IsVisible) Hide();
        if (returnFocus) WindowHelper.ReturnFocus(_source.Hwnd);
    }

    // ---------- 搜索 ----------

    void OnQueryChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        SyncFilterPills();
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    void OnToggleStarFilter(object sender, RoutedEventArgs e) => ToggleQuickFilter("is:star");

    void OnToggleBilingualFilter(object sender, RoutedEventArgs e) => ToggleQuickFilter("is:bilingual");

    void ToggleQuickFilter(string token)
    {
        var text = QueryBox.Text;
        var tokens = Core.Search.SearchSyntax.Tokenize(text);
        var existing = tokens.FirstOrDefault(t => string.Equals(text.Substring(t.Start, t.Length), token, StringComparison.OrdinalIgnoreCase));
        QueryBox.Text = existing is not null
            ? (text[..existing.Start] + text[(existing.Start + existing.Length)..]).Replace("  ", " ").Trim()
            : Core.Search.SearchSyntax.Append(text, token);
        QueryBox.CaretIndex = QueryBox.Text.Length;
        QueryBox.Focus();
        _searchTimer.Stop();
        Refresh();
    }

    void SyncFilterPills()
    {
        var tokens = Core.Search.SearchSyntax.Tokenize(QueryBox.Text);
        StarFilterPill.Tag = tokens.Any(t => !t.Negated && t.Key == Core.Search.FilterKey.Is
            && t.Value.Trim().ToLowerInvariant() is "star" or "starred" or "星标") ? "active" : null;
        BilingualFilterPill.Tag = tokens.Any(t => !t.Negated && t.Key == Core.Search.FilterKey.Is
            && t.Value.Trim().ToLowerInvariant() is "bilingual" or "双语") ? "active" : null;
    }

    void OnCopyPreviewTranslation(object sender, RoutedEventArgs e) => CopyTranslation();

    void CopyTranslation()
    {
        if (_busy || ResultList.SelectedItem is not ResultRow row) return;
        var excerpt = _services.Excerpts.Get(row.Id);
        if (excerpt is not { DeletedAt: null, Translation.Length: > 0 }) return;
        if (!SetClipboard(excerpt.Translation)) return;
        Dismiss(returnFocus: true);
    }

    void Refresh()
    {
        var query = QueryBox.Text.Trim();
        var searching = query.Length > 0;
        IReadOnlyList<ExcerptSummary> items;
        try
        {
            if (searching)
            {
                // 星标的排在最前
                items = _services.Excerpts.Query(new ExcerptFilter { Search = query, Limit = SearchLimit, StarredFirst = true });
            }
            else
            {
                // 不输入时：先列出星标（常用的内容），再列最近保存的
                var starred = _services.Excerpts.Query(new ExcerptFilter { Starred = true, Limit = StarredLimit });
                var ids = starred.Select(s => s.Id).ToHashSet();
                var recent = _services.Excerpts.Query(new ExcerptFilter { Limit = RecentLimit + ids.Count })
                    .Where(r => !ids.Contains(r.Id)).Take(RecentLimit);
                items = [.. starred, .. recent];
                _starredShown = starred.Count;
            }
        }
        catch (Exception ex)
        {
            _services.Log.Event("search-error", ex.GetType().Name);
            items = [];
            ShowStatus("搜索失败：" + ex.Message);
        }

        var rows = items.Select(e => new ResultRow
        {
            Id = e.Id,
            Preview = e.Preview.Length > 0 ? e.Preview : "（空白）",
            Meta = string.Join(" · ", new[] { FormatTime(e.CreatedAt), e.CategoryName, e.SourceApp, e.Tags }.Where(s => s.Length > 0)),
            Query = query,
            Starred = e.Starred,
        }).ToList();

        ResultList.ItemsSource = rows;
        ResultList.SelectedIndex = rows.Count > 0 ? 0 : -1;
        if (rows.Count > 0) ResultList.ScrollIntoView(rows[0]);

        SectionText.Text = searching ? "搜索结果" : _starredShown > 0 ? "星标 · 最近保存" : "最近保存";
        CountText.Text = searching
            ? rows.Count >= SearchLimit ? $"前 {SearchLimit} 条" : $"{rows.Count} 条"
            : "";
        EmptyText.Text = searching ? "没有找到匹配的摘录。" : "还没有摘录。选中文字后点划词工具条或按快捷键保存。";
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    static string FormatTime(DateTime utc)
    {
        var local = utc.ToLocalTime();
        var today = DateTime.Today;
        if (local.Date == today) return "今天 " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (local.Date == today.AddDays(-1)) return "昨天 " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return local.ToString(local.Year == today.Year ? "M月d日" : "yyyy年M月d日", CultureInfo.InvariantCulture);
    }

    void ShowStatus(string? error)
    {
        StatusText.Text = error ?? "";
        StatusText.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        HintText.Visibility = error is null ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- 键盘 ----------

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        // 按住 Alt 时 WPF 报告的是 Key.System，真正的键在 SystemKey 里
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var inPreview = PreviewBox.IsKeyboardFocusWithin;
        if (key == Key.T && mods == ModifierKeys.Control)
        {
            CopyTranslation();
            e.Handled = true;
            return;
        }
        if (key == Key.E && mods == ModifierKeys.Control)
        {
            if (_editing)
            {
                FinishEdit();
                QueryBox.Focus();
            }
            else BeginEdit();
            e.Handled = true;
            return;
        }
        // 编辑正文时，按键都交给输入框（回车是换行），Esc 保存并回到搜索框
        if (_editing && inPreview)
        {
            if (key != Key.Escape) return;
            FinishEdit();
            QueryBox.Focus();
            e.Handled = true;
            return;
        }
        // 焦点在全文预览里时，方向键、翻页键用来移动光标和选字，不切换结果
        if (inPreview && key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Left or Key.Right or Key.Home or Key.End)
            return;
        switch (key)
        {
            case Key.Tab when mods == ModifierKeys.None:
                SetPreview(!_previewOpen);
                QueryBox.Focus();
                break;
            case Key.Right when mods == ModifierKeys.None && !_previewOpen && QueryBox.IsKeyboardFocused
                                && QueryBox.SelectionLength == 0 && QueryBox.CaretIndex == QueryBox.Text.Length
                                && ResultList.SelectedItem is not null:
                SetPreview(true);
                break;
            case Key.Escape when inPreview:
                QueryBox.Focus();
                break;
            case Key.Enter when mods == ModifierKeys.Alt:
                Copy(cite: true);
                break;
            case Key.Enter when mods == (ModifierKeys.Alt | ModifierKeys.Shift):
                _ = PasteAsync(cite: true);
                break;
            case Key.Escape:
                Dismiss(returnFocus: true);
                break;
            case Key.Down:
                Move(1);
                break;
            case Key.Up:
                Move(-1);
                break;
            case Key.PageDown:
                Move(6);
                break;
            case Key.PageUp:
                Move(-6);
                break;
            case Key.Enter when mods == ModifierKeys.Control:
                OpenInLibrary();
                break;
            case Key.Enter when mods == ModifierKeys.Shift:
                _ = PasteAsync();
                break;
            case Key.Enter when mods == ModifierKeys.None:
                Copy();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    void Move(int delta)
    {
        var count = ResultList.Items.Count;
        if (count == 0) return;
        var index = Math.Clamp(ResultList.SelectedIndex + delta, 0, count - 1);
        ResultList.SelectedIndex = index;
        ResultList.ScrollIntoView(ResultList.Items[index]);
    }

    void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultList.SelectedItem is ResultRow) Copy();
    }

    // ---------- 操作 ----------

    /// <summary>读出选中那条的完整正文（列表里只有开头）。cite 为 true 时附上来源标题和链接。</summary>
    string? SelectedBody(bool cite = false)
    {
        if (ResultList.SelectedItem is not ResultRow row) return null;
        var excerpt = _services.Excerpts.Get(row.Id);
        if (excerpt is null || excerpt.DeletedAt is not null)
        {
            ShowStatus("这条摘录已被删除。");
            Refresh();
            return null;
        }
        // 在全文预览里选中了一部分：只用这一部分（带出处时出处照常附上）
        if (PreviewSelection(row.Id) is { } part)
        {
            if (!cite) return part;
            excerpt = new Excerpt
            {
                Id = excerpt.Id, Body = part, SourceTitle = excerpt.SourceTitle, SourceApp = excerpt.SourceApp, SourceUrl = excerpt.SourceUrl,
            };
        }
        return cite ? Citation.Format(excerpt, _services.Settings.CitationStyle) : excerpt.Body;
    }

    bool SetClipboard(string text)
    {
        try
        {
            Clipboard.SetDataObject(text, true);
            return true;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            ShowStatus("剪贴板正被其他程序占用，请稍后再试。");
            return false;
        }
    }

    void Copy(bool cite = false)
    {
        if (_busy || SelectedBody(cite) is not { } body || !SetClipboard(body)) return;
        Dismiss(returnFocus: true);
    }

    void OpenInLibrary()
    {
        if (_busy || ResultList.SelectedItem is not ResultRow row) return;
        var query = QueryBox.Text.Trim();
        Dismiss();
        App.Current.OpenInLibrary(row.Id, query);
    }

    /// <summary>
    /// 复制后切回原窗口并发送 Ctrl+V。正文会留在剪贴板里（目标程序可能稍后才读取，不能马上还原）。
    /// 原窗口已关闭、是桌面/任务栏，或者是随摘自己时，只复制。
    /// </summary>
    async Task PasteAsync(bool cite = false)
    {
        if (_busy || SelectedBody(cite) is not { } body || !SetClipboard(body)) return;
        var target = _source.Hwnd;
        if (!CanPasteInto(target))
        {
            Dismiss();
            return;
        }

        _busy = true;
        try
        {
            // 先等 Shift、Enter 松开再切换窗口：否则目标程序会收到 Ctrl+Shift+V，或者被按住的回车连发换行
            await KeyboardInput.WaitForReleaseAsync([0x10, 0x11, 0x12, 0x0D, 0x5B, 0x5C], 1500);
            Dismiss();
            SetForegroundWindow(target);
            for (var i = 0; i < 30 && GetForegroundWindow() != target; i++) await Task.Delay(10);
            if (GetForegroundWindow() != target)
            {
                _services.Log.Event("search", "paste skipped: foreground changed");
                return;
            }
            KeyboardInput.SendPaste();
            _services.Log.Event("search", "pasted");
        }
        finally
        {
            _busy = false;
        }
    }

    static bool CanPasteInto(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || IsIconic(hwnd)) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == Environment.ProcessId) return false;
        var cls = new StringBuilder(64);
        GetClassName(hwnd, cls, cls.Capacity);
        return cls.ToString() is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "NotifyIconOverflowWindow");
    }

    void OnDeactivated(object? sender, EventArgs e)
    {
        // 点到别的窗口就收起（不抢回焦点）
        if (!_busy) Dismiss();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (App.Current.IsExiting) return;
        e.Cancel = true;
        Dismiss();
    }
}
