using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Suizhai.Hotkeys;

namespace Suizhai.Ui;

/// <summary>
/// 设置窗口：左侧分页（可搜索），每一项改动立即生效并保存，没有"保存 / 取消"。
/// 快捷键在离开输入框时生效（注册失败就退回原来的组合）；排除程序列表在离开输入框时生效。
/// 各标签页逻辑按职责拆分为 Appearance / Capture / Translation / Data / Update 五个局部文件。
/// </summary>
public partial class SettingsWindow : Window
{
    sealed record Option(int Value, string Label);
    sealed record StyleOption(string Value, string Label);
    sealed record FontOption(string Value, string Label);
    sealed record SpacingOption(double Value, string Label);
    sealed record HomeOption(string Value, string Label);
    sealed record PageItem(int Index, string Title, string Icon);
    sealed record SearchHit(int PageIndex, string Page, string Title, FrameworkElement Section, string SearchText);

    static readonly Option[] DelayOptions =
        [new(0, "立即"), new(150, "0.15 秒（默认）"), new(300, "0.3 秒"), new(600, "0.6 秒")];

    static readonly Option[] AutoHideOptions =
        [new(3, "3 秒"), new(4, "4 秒（默认）"), new(6, "6 秒"), new(10, "10 秒")];

    static readonly Option[] KeepOptions =
        [new(7, "7"), new(14, "14（默认）"), new(30, "30"), new(60, "60")];

    static readonly StyleOption[] CitationOptions =
        [new("text", "纯文本：正文 + ——《标题》链接"), new("markdown", "Markdown 引用块")];

    static readonly SpacingOption[] SpacingOptions =
        [new(1.6, "紧凑（1.6 倍）"), new(1.8, "适中（1.8 倍，默认）"), new(2.0, "宽松（2.0 倍）")];

    static readonly HomeOption[] HomeOptions =
        [new("overview", "概览（回顾、日历、最近在读）"), new("all", "全部摘录")];

    readonly AppServices _services;
    readonly List<ScrollViewer> _pages;
    readonly List<SearchHit> _sections = [];

    /// <summary>程序在填充控件时置位，避免把初始化当成用户修改。</summary>
    bool _loading = true;
    bool _closed;

    Hotkey? _capture;
    Hotkey? _library;
    Hotkey? _search;
    Hotkey? _ocr;

    public SettingsWindow(AppServices services)
    {
        _services = services;
        InitializeComponent();
        _pages = Pages.Children.OfType<ScrollViewer>().ToList();
        foreach (var page in _pages) page.ScrollChanged += (_, _) => UpdateScrollHint();
        PageList.ItemsSource = _pages.Select((p, i) =>
        {
            var parts = ((string)p.Tag).Split('|');
            return new PageItem(i, parts[0], parts[1]);
        }).ToList();
        IndexSections();

        var s = services.Settings;
        AutoStartBox.IsChecked = SystemIntegration.IsAutoStartEnabled();
        ReviewBox.IsChecked = s.ReviewEnabled;
        TrashPurgeBox.IsChecked = s.TrashAutoPurge;
        HomeBox.ItemsSource = HomeOptions;
        HomeBox.SelectedItem = HomeOptions.FirstOrDefault(o => o.Value == s.LibraryHome) ?? HomeOptions[0];
        OcrAutoTidyBox.IsChecked = s.OcrAutoTidy;
        RememberCategoryBox.IsChecked = s.RememberSourceCategory;
        CitationStyleBox.ItemsSource = CitationOptions;
        CitationStyleBox.SelectedItem = CitationOptions.FirstOrDefault(o => o.Value == s.CitationStyle) ?? CitationOptions[0];

        LoadAppearance();

        _capture = Hotkey.Parse(s.CaptureHotkey);
        _library = Hotkey.Parse(s.LibraryHotkey);
        _search = Hotkey.Parse(s.SearchHotkey);
        _ocr = Hotkey.Parse(s.OcrHotkey);
        ShowHotkeys();

        LoadToolbarSettings();
        LoadTranslationSettings();

        NotesSyncBox.IsChecked = s.NotesSyncEnabled;
        UpdateNotesStatus();
        if (App.Current.NotesSync is { } sync)
        {
            sync.Completed += UpdateNotesStatus;
            Closed += (_, _) => sync.Completed -= UpdateNotesStatus;
        }

        DataPathBox.Text = services.DataDirectory;
        LoadAutoBackupSettings();
        UpdateMirrorStatus();

        VersionText.Text = $"版本 {Update.UpdateService.ReadCurrentVersion()}";
        ManualButton.IsEnabled = File.Exists(ManualPath);

        ShowPage(0);
        _loading = false;
        Closed += (_, _) =>
        {
            _closed = true;
            _translationTestCts?.Cancel();
            _updateCts?.Cancel();
            App.Current.RegisterHotkeysFromSettings();
        };
        ContentRendered += (_, _) => WindowHelper.FitAndCenter(this);
    }

    // ---------- 页面与搜索 ----------

    public void ShowTranslationPage() => ShowPage(Library.SettingsPage.Translation);

    /// <summary>按强类型设置页切换。</summary>
    public void ShowPage(Library.SettingsPage page) => ShowPage((int)page);

    /// <summary>按设置页索引切换。</summary>
    public void ShowPage(int index)
    {
        index = Math.Clamp(index, 0, _pages.Count - 1);
        for (var i = 0; i < _pages.Count; i++) _pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        if (PageList.SelectedIndex != index) PageList.SelectedIndex = index;
        Dispatcher.BeginInvoke(UpdateScrollHint, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void UpdateScrollHint()
    {
        if (_closed) return;
        var active = _pages.FirstOrDefault(p => p.Visibility == Visibility.Visible);
        var hasMore = active is not null && active.ScrollableHeight > 10 && active.VerticalOffset < active.ScrollableHeight - 8;
        ScrollMoreHint.Visibility = hasMore ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnPageSelected(object sender, SelectionChangedEventArgs e)
    {
        if (PageList.SelectedItem is PageItem page) ShowPage(page.Index);
    }

    /// <summary>找出每页里标了 SettingsSearch.Title 的节，启动时预缓存可检索文本，避免输入时反复遍历逻辑树。</summary>
    void IndexSections()
    {
        for (var i = 0; i < _pages.Count; i++)
        {
            var pageTitle = ((string)_pages[i].Tag).Split('|')[0];
            foreach (var element in LogicalDescendants(_pages[i]).OfType<FrameworkElement>())
                if (SettingsSearch.GetTitle(element) is { } title)
                    _sections.Add(new SearchHit(i, pageTitle, title, element, BuildSearchableText(pageTitle, title, element)));
        }
    }

    static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var d in LogicalDescendants(child)) yield return d;
        }
    }

    /// <summary>一节里能被搜到的文字：标题、关键词、说明、选项文字。</summary>
    static string BuildSearchableText(string page, string title, FrameworkElement section)
    {
        var parts = new List<string> { page, title, SettingsSearch.GetKeywords(section) };
        foreach (var d in LogicalDescendants(section))
        {
            if (d is TextBlock { Text.Length: > 0 } tb) parts.Add(tb.Text);
            else if (d is ContentControl { Content: string text }) parts.Add(text);
        }
        return string.Join(" ", parts);
    }

    void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        var terms = SearchBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0)
        {
            ResultList.Visibility = Visibility.Collapsed;
            NoResultText.Visibility = Visibility.Collapsed;
            PageList.Visibility = Visibility.Visible;
            return;
        }
        var hits = _sections.Where(h => terms.All(t => h.SearchText.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();
        ResultList.ItemsSource = hits;
        PageList.Visibility = Visibility.Collapsed;
        ResultList.Visibility = hits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoResultText.Visibility = hits.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (hits.Count > 0) ResultList.SelectedIndex = 0;
    }

    void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchBox.Text.Length > 0)
        {
            SearchBox.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && ResultList.SelectedItem is SearchHit hit)
        {
            Reveal(hit);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && ResultList.Visibility == Visibility.Visible)
        {
            (ResultList.ItemContainerGenerator.ContainerFromIndex(Math.Max(0, ResultList.SelectedIndex)) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
    }

    void OnResultClicked(object sender, MouseButtonEventArgs e)
    {
        if (ResultList.SelectedItem is SearchHit hit) Reveal(hit);
    }

    void OnResultKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ResultList.SelectedItem is SearchHit hit)
        {
            Reveal(hit);
            e.Handled = true;
        }
    }

    /// <summary>跳到这一节所在的页，滚到它，并用琥珀色轻轻闪一下。</summary>
    void Reveal(SearchHit hit)
    {
        ShowPage(hit.PageIndex);
        hit.Section.UpdateLayout();
        hit.Section.BringIntoView();
        if (hit.Section is Panel panel && TryFindResource("MarkerSoftBrush") is SolidColorBrush marker)
        {
            var flash = new SolidColorBrush(marker.Color);
            panel.Background = flash;
            var fade = new ColorAnimation(marker.Color, Color.FromArgb(0, marker.Color.R, marker.Color.G, marker.Color.B),
                new Duration(TimeSpan.FromMilliseconds(Animations.Enabled ? 1400 : 1)))
            {
                BeginTime = TimeSpan.FromMilliseconds(Animations.Enabled ? 300 : 900),
            };
            fade.Completed += (_, _) => panel.Background = null;
            flash.BeginAnimation(SolidColorBrush.ColorProperty, fade);
        }
    }

    // ---------- 保存与关闭 ----------

    /// <summary>每次改动后保存设置文件，并通知打开的窗口。</summary>
    void Save()
    {
        var ok = App.Current.TrySaveSettings();
        SaveError.Text = ok ? "" : "设置已生效，但设置文件保存失败（磁盘满或没有写入权限），重启后会恢复原样。";
        SaveError.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        _services.NotifySettingsChanged();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (App.Current.IsExiting)
        {
            _updateCts?.Cancel();
            base.OnClosing(e);
            return;
        }
        if (_applyingUpdate)
        {
            e.Cancel = true;
            return;
        }
        if (_downloadingUpdate)
        {
            var answer = MessageBox.Show(this, "正在下载更新包，关闭设置窗口会取消本次下载，确定关闭吗？", "随摘 · 版本更新",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _updateCts?.Cancel();
        }
        // 正在编辑的排除列表、快捷键：关窗口时也生效
        if (ExcludedBox.IsKeyboardFocusWithin) ApplyToolbar();
        if (IsEditingHotkey) ApplyHotkeys();
        if (HasPendingTranslationChanges())
        {
            var answer = MessageBox.Show(this, "翻译设置修改尚未应用，是否在关闭前应用这些改动？", "随摘 · 翻译设置",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            if (answer == MessageBoxResult.Yes && !TryApplyTranslation())
            {
                ShowTranslationPage();
                e.Cancel = true;
                return;
            }
        }
        base.OnClosing(e);
    }

    // ---------- 常规 ----------

    void OnAutoStartChanged(object sender, RoutedEventArgs e)
    {
        var enable = AutoStartBox.IsChecked == true;
        try
        {
            SystemIntegration.SetAutoStart(enable);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            AutoStartBox.IsChecked = !enable;
            MessageBox.Show(this, $"开机自启设置失败：{ex.Message}", "随摘", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void OnCreateShortcuts(object sender, RoutedEventArgs e)
    {
        try
        {
            SystemIntegration.CreateShortcuts();
            ShortcutStatus.Text = "已在桌面和开始菜单创建";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or IOException)
        {
            ShortcutStatus.Text = $"创建失败：{ex.Message}";
        }
    }

    void OnReviewChanged(object sender, RoutedEventArgs e)
    {
        var settings = _services.Settings;
        if (ReviewBox.IsChecked == true && !settings.ReviewEnabled) settings.ReviewHiddenDate = null;
        settings.ReviewEnabled = ReviewBox.IsChecked == true;
        Save();
    }

    void OnHomeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || HomeBox.SelectedItem is not HomeOption option) return;
        _services.Settings.LibraryHome = option.Value;
        Save();
    }

    void OnTrashPurgeChanged(object sender, RoutedEventArgs e)
    {
        _services.Settings.TrashAutoPurge = TrashPurgeBox.IsChecked == true;
        Save();
    }

    void OnRememberCategoryChanged(object sender, RoutedEventArgs e)
    {
        _services.Settings.RememberSourceCategory = RememberCategoryBox.IsChecked == true;
        Save();
    }

    void OnOcrTidyChanged(object sender, RoutedEventArgs e)
    {
        _services.Settings.OcrAutoTidy = OcrAutoTidyBox.IsChecked == true;
        Save();
    }

    void OnCitationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _services.Settings.CitationStyle = (CitationStyleBox.SelectedItem as StyleOption)?.Value ?? "text";
        Save();
    }
}
