using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Suizhai.Core.Settings;
using Suizhai.Library;

namespace Suizhai.Ui;

/// <summary>
/// 摘录库窗口：负责自定义标题栏、响应式三栏布局、工作区切换与快捷键转发。
/// 对话框与系统集成委托给 <see cref="WpfLibraryUi"/>，性能/调试钩子位于 LibraryWindow.Perf.cs。
/// 关闭时只是隐藏到托盘。
/// </summary>
public partial class LibraryWindow : Window
{
    readonly LibraryViewModel _vm;
    MaterialListsView? _materials;
    bool _showMaterials;
    bool _compactDetail;
    bool _closed;
    string? _lastNavKey;
    bool IsCompact => (ActualWidth > 0 ? ActualWidth : Width) < 1060;

    public LibraryWindow(AppServices services)
    {
        InitializeComponent();
        _vm = new LibraryViewModel(services, new WpfLibraryUi(this, services));
        _vm.MaterialListsRequested += AddToMaterialList;
        _vm.OpenMaterialListsWorkspaceRequested += OpenMaterialListsWorkspace;
        _vm.SelectionApplied += ListPane.ApplySelection;
        _vm.RevealRequested += id =>
        {
            ListPane.Reveal(id);
            OpenSelection();
        };
        _vm.FocusSearchRequested += FocusSearch;
        _vm.HighlightRequested += DetailView.SetHighlight;
        _vm.FocusBodyRequested += () =>
        {
            OpenSelection();
            DetailView.FocusBody();
        };
        ListPane.OpenSelectionRequested += OpenSelection;
        Sidebar.NavigationActivated += () =>
        {
            _showMaterials = _compactDetail = false;
            ApplyLayout();
        };
        _vm.ToastShown += () => Animations.SlideUpIn(Toast);
        _vm.StarLit += DetailView.PopStar;
        _vm.Palette.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(CommandPaletteViewModel.IsOpen)) return;
            if (_vm.Palette.IsOpen)
            {
                _focusBeforePalette = Keyboard.FocusedElement as IInputElement;
                Animations.FadeIn(PalettePanel, 100);
                Dispatcher.BeginInvoke(() => { PaletteBox.Focus(); Keyboard.Focus(PaletteBox); }, System.Windows.Threading.DispatcherPriority.Input);
            }
            else if (_focusBeforePalette is UIElement { IsVisible: true } previous) previous.Focus();
        };
        _vm.Palette.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CommandPaletteViewModel.SelectedIndex) && PaletteList.SelectedItem is { } item)
                PaletteList.ScrollIntoView(item);
        };
        // 回顾打开时让卡片拿到焦点（按键由窗口转给它），关闭后焦点回到原处
        _vm.ReviewSession.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ReviewSessionViewModel.IsOpen)) return;
            ApplyLayout();
            if (_vm.ReviewSession.IsOpen)
            {
                _focusBeforeReview = Keyboard.FocusedElement as IInputElement;
                Animations.FadeIn(ReviewView, 120);
                Dispatcher.BeginInvoke(() => Keyboard.Focus(ReviewView), System.Windows.Threading.DispatcherPriority.Input);
            }
            else if (_focusBeforeReview is UIElement { IsVisible: true } previous) previous.Focus();
        };
        ReviewView.Focusable = true;
        ReviewView.FocusVisualStyle = null;
        // 藏在托盘里时不跟着数据变动刷新，显示出来时补一次
        _vm.IsShown = false;
        IsVisibleChanged += (_, _) =>
        {
            _vm.IsShown = IsVisible;
            if (IsVisible) Dispatcher.BeginInvoke(_vm.CheckMarkupRules, System.Windows.Threading.DispatcherPriority.Background);
        };
        DataContext = _vm;
        _lastNavKey = _vm.CurrentNav?.Key;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LibraryViewModel.IsSidebarCollapsed) or nameof(LibraryViewModel.IsFocusMode)) ApplyLayout(animate: true);
            else if (e.PropertyName == nameof(LibraryViewModel.CurrentNav) && _lastNavKey != _vm.CurrentNav?.Key)
            {
                _lastNavKey = _vm.CurrentNav?.Key;
                _showMaterials = false;
                _compactDetail = false;
                ApplyLayout();
            }
            else if (e.PropertyName == nameof(LibraryViewModel.IsOverview))
            {
                ApplyLayout();
                if (_vm.IsOverview && IsVisible) Animations.FadeIn(OverviewView);
            }
            else if (e.PropertyName == nameof(LibraryViewModel.Pane) && IsVisible)
            {
                ApplyLayout();
                if (_vm.Pane == LibraryPane.Detail) Animations.FadeIn(DetailView);
                else if (_vm.Pane == LibraryPane.Batch) Animations.FadeIn(BatchView);
            }
        };
        SizeChanged += (_, _) => ApplyLayout();
        Closed += (_, _) =>
        {
            _closed = true;
            ThemeService.Changed -= SyncThemeIcon;
            _captionSource?.RemoveHook(CaptionHook);
            _captionSource = null;
            _vm.Dispose();
        };
        ThemeService.Changed += SyncThemeIcon;
        SyncThemeIcon();
        ApplyLayout();
    }

    void SyncThemeIcon()
    {
        if (ThemeToggleButton is null) return;
        ThemeToggleButton.Content = ThemeService.IsDark ? "\uE706" : "\uE708";
        ThemeToggleButton.ToolTip = ThemeService.IsDark ? "切换到暖纸浅色" : "切换到夜读深色";
    }

    void OnToggleTheme(object sender, RoutedEventArgs e)
    {
        Settings.Theme = ThemeService.IsDark ? "light" : "dark";
        ThemeService.ApplyTheme(Settings.Theme);
        App.Current.TrySaveSettings();
        _vm.ShowToast(ThemeService.IsDark ? "已切换到夜读深色" : "已切换到暖纸浅色", canUndo: false);
    }

    // ---------- 从别的程序拖进来的文件、文字 ----------

    void OnWindowDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(LibraryViewModel.ExcerptDragFormat) || e.Data.GetDataPresent(typeof(NavItem)))
            e.Effects = DragDropEffects.None;
        else
            e.Effects = DroppedContent.CanAccept(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    async void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(LibraryViewModel.ExcerptDragFormat) || e.Data.GetDataPresent(typeof(NavItem))) return;
        if (!DroppedContent.CanAccept(e.Data)) return;
        e.Handled = true;
        Cursor = Cursors.Wait;
        try
        {
            var (pieces, skipped) = await DroppedContent.ReadAsync(e.Data, _vm.Services.Settings.OcrAutoTidy);
            if (_closed) return;
            _vm.ImportDropped(pieces, skipped);
        }
        catch (Exception ex)
        {
            if (!_closed) _vm.Ui.Inform("随摘", $"拖入内容读取失败：{ex.Message}", DialogIcon.Warning);
        }
        finally
        {
            if (!_closed) Cursor = null;
        }
    }

    // ---------- 命令面板 ----------

    IInputElement? _focusBeforePalette;
    IInputElement? _focusBeforeReview;

    void OnPaletteKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: _vm.Palette.Move(1); break;
            case Key.Up: _vm.Palette.Move(-1); break;
            case Key.PageDown: _vm.Palette.Move(8); break;
            case Key.PageUp: _vm.Palette.Move(-8); break;
            case Key.Enter: _vm.Palette.Execute(); break;
            case Key.Escape: _vm.Palette.Close(); break;
            default: return;
        }
        e.Handled = true;
    }

    void OnPaletteClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject hit
            && ItemsControl.ContainerFromElement(PaletteList, hit) is ListBoxItem { DataContext: PaletteItem item })
            _vm.Palette.Execute(item);
    }

    void OnPaletteBackdrop(object sender, MouseButtonEventArgs e) => _vm.Palette.Close();

    // ---------- 自定义标题栏 ----------

    System.Windows.Interop.HwndSource? _captionSource;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _captionSource = System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        _captionSource?.AddHook(CaptionHook);
        UpdateCaption();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        UpdateCaption();
    }

    void UpdateCaption()
    {
        var maximized = WindowState == WindowState.Maximized;
        MaxButton.Content = maximized ? "" : "";
        MaxButton.ToolTip = maximized ? "向下还原" : "最大化";
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (maximized && hwnd != IntPtr.Zero)
        {
            var dpi = Native.NativeMethods.GetDpiForWindow(hwnd);
            var scale = dpi / 96.0;
            var x = (Native.NativeMethods.GetSystemMetricsForDpi(Native.NativeMethods.SM_CXSIZEFRAME, dpi)
                     + Native.NativeMethods.GetSystemMetricsForDpi(Native.NativeMethods.SM_CXPADDEDBORDER, dpi)) / scale;
            var y = (Native.NativeMethods.GetSystemMetricsForDpi(Native.NativeMethods.SM_CYSIZEFRAME, dpi)
                     + Native.NativeMethods.GetSystemMetricsForDpi(Native.NativeMethods.SM_CXPADDEDBORDER, dpi)) / scale;
            Root.Margin = new Thickness(x, y, x, y);
        }
        else Root.Margin = new Thickness(0);
    }

    void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>鼠标在最大化按钮上时告诉系统这里是 HTMAXBUTTON，Windows 11 会弹出贴靠布局；按下、松开也由这里处理。</summary>
    IntPtr CaptionHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Native.NativeMethods.WM_NCHITTEST:
                if (IsOverMaxButton(lParam))
                {
                    handled = true;
                    return Native.NativeMethods.HTMAXBUTTON;
                }
                if (MaxButton.Tag is not null) MaxButton.Tag = null;
                break;
            case Native.NativeMethods.WM_NCMOUSEMOVE:
                MaxButton.Tag = wParam == Native.NativeMethods.HTMAXBUTTON ? MaxButton.Tag as string == "pressed" ? "pressed" : "hover" : null;
                break;
            case Native.NativeMethods.WM_NCMOUSELEAVE:
                MaxButton.Tag = null;
                break;
            case Native.NativeMethods.WM_NCLBUTTONDOWN when wParam == Native.NativeMethods.HTMAXBUTTON:
                MaxButton.Tag = "pressed";
                handled = true;
                break;
            case Native.NativeMethods.WM_NCLBUTTONUP when wParam == Native.NativeMethods.HTMAXBUTTON:
                MaxButton.Tag = null;
                OnMaximize(MaxButton, new RoutedEventArgs());
                handled = true;
                break;
        }
        return IntPtr.Zero;
    }

    bool IsOverMaxButton(IntPtr lParam)
    {
        if (!MaxButton.IsVisible) return false;
        var x = (short)((long)lParam & 0xFFFF);
        var y = (short)(((long)lParam >> 16) & 0xFFFF);
        var p = MaxButton.PointFromScreen(new Point(x, y));
        return p.X >= 0 && p.Y >= 0 && p.X < MaxButton.ActualWidth && p.Y < MaxButton.ActualHeight;
    }

    // ---------- 布局：栏宽、侧栏收起、专注阅读、窗口位置 ----------

    const double CollapsedSidebarWidth = 0;
    const double FocusReadingWidth = 820;

    AppSettings Settings => _vm.Services.Settings;

    void ApplyLayout(bool animate = false)
    {
        var overview = _vm.IsOverview && !_showMaterials;
        var focus = _vm.IsFocusMode && !overview && !_showMaterials;
        var collapsed = _vm.IsSidebarCollapsed;
        var compact = IsCompact && !focus;
        var showingList = !overview && !_showMaterials && !focus && (!compact || !_compactDetail || _vm.Pane == LibraryPane.Empty);
        var showingDetail = !overview && !_showMaterials && (!compact || !showingList);

        Sidebar.Visibility = VisibleIf(!focus && !_showMaterials && !collapsed);
        SidebarToggleButton.Visibility = VisibleIf(!focus && !_showMaterials);
        ListPane.Visibility = VisibleIf(showingList);
        DetailArea.Visibility = VisibleIf(showingDetail);
        CompactBack.Visibility = VisibleIf(compact && showingDetail);
        OverviewView.Visibility = VisibleIf(overview);
        MaterialsArea.Visibility = VisibleIf(_showMaterials);
        SearchBar.Visibility = VisibleIf(!_showMaterials && !_vm.ReviewSession.IsOpen);
        OverviewTab.IsEnabled = LibraryTab.IsEnabled = MaterialsTab.IsEnabled = !_vm.ReviewSession.IsOpen;
        OverviewTab.Tag = overview ? "active" : null;
        LibraryTab.Tag = !overview && !_showMaterials ? "active" : null;
        MaterialsTab.Tag = _showMaterials ? "active" : null;
        SidebarSplitter.Visibility = VisibleIf(!focus && !collapsed && !compact && !overview && !_showMaterials);
        ListSplitter.Visibility = VisibleIf(showingList && showingDetail);
        Grid.SetColumnSpan(ListPane, compact ? 2 : 1);
        Grid.SetColumn(DetailArea, compact ? 1 : 2);
        Grid.SetColumnSpan(DetailArea, compact ? 2 : 1);

        if (focus)
        {
            SidebarColumn.MinWidth = ListColumn.MinWidth = 0;
            SidebarColumn.Width = ListColumn.Width = new GridLength(0);
        }
        else
        {
            var width = ActualWidth > 0 ? ActualWidth : Width;
            SidebarColumn.MinWidth = collapsed ? 0 : 180;
            SidebarColumn.MaxWidth = collapsed ? 0 : Math.Clamp(width - 780, 180, 340);
            SidebarColumn.Width = new GridLength(collapsed ? CollapsedSidebarWidth :
                Math.Min(Settings.LibrarySidebarWidth, SidebarColumn.MaxWidth));
            ListColumn.MinWidth = compact ? 0 : 300;
            ListColumn.MaxWidth = compact ? 640 : Math.Clamp(width - SidebarColumn.Width.Value - 440, 300, 640);
            ListColumn.Width = new GridLength(compact ? 0 : Math.Min(Settings.LibraryListWidth, ListColumn.MaxWidth));
        }
        DetailArea.MaxWidth = focus ? FocusReadingWidth : double.PositiveInfinity;
        if (animate && !collapsed && Sidebar.IsVisible) Animations.FadeIn(Sidebar, 130);
    }

    static Visibility VisibleIf(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;

    void OpenSelection()
    {
        if (_vm.Pane == LibraryPane.Empty) return;
        var focusBack = IsCompact && !_vm.IsFocusMode && (!_compactDetail || _showMaterials);
        _showMaterials = false;
        _compactDetail = true;
        ApplyLayout();
        if (focusBack) CompactBack.Focus();
    }

    void OnBackToList(object sender, RoutedEventArgs e)
    {
        _compactDetail = false;
        ApplyLayout();
        ListPane.FocusSelection();
    }

    void FocusSearch()
    {
        _showMaterials = _compactDetail = false;
        ApplyLayout();
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchBox.Text.Length > 0)
        {
            _vm.ClearSearchCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _vm.Pane == LibraryPane.Detail)
        {
            if (IsCompact) OpenSelection();
            e.Handled = DetailView.GoMatch(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
        }
        else if (e.Key == Key.Down && !_vm.IsFocusMode)
        {
            _compactDetail = false;
            ApplyLayout();
            e.Handled = ListPane.FocusSelection();
        }
    }

    void OnFilterMenu(object sender, RoutedEventArgs e) => LibraryMenus.Show(_vm.FilterMenu(), (FrameworkElement)sender);

    void OnSplitterDragged(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (!_vm.IsSidebarCollapsed) Settings.LibrarySidebarWidth = Math.Round(SidebarColumn.ActualWidth);
        Settings.LibraryListWidth = Math.Round(ListColumn.ActualWidth);
        App.Current.TrySaveSettings();
    }

    bool _boundsRestored;

    /// <summary>第一次显示前调用：按上次关闭时的位置和大小摆放。没有记录时返回 false（由调用方放到活动窗口所在的显示器）。</summary>
    public bool TryRestoreBounds()
    {
        if (_boundsRestored) return true;
        _boundsRestored = true;
        if (Settings.LibraryBounds is not { Width: >= 400, Height: >= 300 } b
            || !double.IsFinite(b.Left) || !double.IsFinite(b.Top)) return false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top, Width, Height) = (b.Left, b.Top, b.Width, b.Height);
        if (b.Maximized) WindowState = WindowState.Maximized;
        return true;
    }

    /// <summary>记下窗口位置、大小和栏宽（隐藏到托盘、退出时）。</summary>
    public void SaveLayout()
    {
        if (!IsLoaded) return;
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (r.IsEmpty || r.Width < 1) return;
        Settings.LibraryBounds = new WindowBounds
        {
            Left = Math.Round(r.Left), Top = Math.Round(r.Top), Width = Math.Round(r.Width), Height = Math.Round(r.Height),
            Maximized = WindowState == WindowState.Maximized,
        };
        App.Current.TrySaveSettings();
    }

    /// <summary>在"全部"中搜索指定文字（划词工具条的"搜库"）。</summary>
    public void SearchFor(string text)
    {
        _showMaterials = false;
        _vm.SearchFor(text);
        ApplyLayout();
    }

    void OnOverviewTab(object sender, RoutedEventArgs e)
    {
        _showMaterials = false;
        _vm.OpenOverview();
        ApplyLayout();
    }

    void OnLibraryTab(object sender, RoutedEventArgs e)
    {
        _showMaterials = false;
        _vm.LeaveOverview();
        ApplyLayout();
    }

    void OnMaterialLists(object sender, RoutedEventArgs e)
    {
        if (_showMaterials || !_vm.ConfirmDiscardChanges()) return;
        if (!_vm.ToastCanUndo) _vm.DismissToastCommand.Execute(null);
        if (_materials is null)
        {
            _materials = new MaterialListsView(_vm.Services, _vm.Ui);
            _materials.OpenExcerptRequested += id => _vm.OpenExcerpt(id);
            MaterialsArea.Content = _materials;
        }
        _showMaterials = true;
        ApplyLayout();
        _materials.Refresh();
    }

    void OpenMaterialListsWorkspace() => OnMaterialLists(this, new RoutedEventArgs());

    void AddToMaterialList(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0 || !_vm.ConfirmDiscardChanges()) return;
        var picker = new MaterialPickerWindow(_vm.Services, ids) { Owner = this };
        if (picker.ShowDialog() == true && picker.Result is { } result)
            _vm.ShowToast(result, canUndo: false);
    }

    /// <summary>在"全部"中按 query 搜索并打开指定摘录（快速搜索的 Ctrl+Enter）。</summary>
    public void ShowExcerpt(long id, string query)
    {
        _showMaterials = false;
        _vm.ShowExcerpt(id, query);
        ApplyLayout();
    }

    /// <summary>有未保存修改时询问。返回 false 表示用户取消。</summary>
    public bool ConfirmDiscardChanges() => _vm.ConfirmDiscardChanges();

    void OnFindCommand(object sender, ExecutedRoutedEventArgs e)
    {
        if (_vm.ReviewSession.IsOpen) return;
        FocusSearch();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && _vm.IsFocusMode)
        {
            _vm.IsFocusMode = false;
            e.Handled = true;
        }
        else if (!e.Handled && e.Key == Key.Escape && IsCompact && _compactDetail && !_showMaterials)
        {
            OnBackToList(this, e);
            e.Handled = true;
        }
    }

    void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm.ReviewSession.IsOpen)
        {
            e.Handled = ReviewView.HandleKey(e) || Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            return;
        }
        if (_showMaterials && (e.Key == Key.F11 || (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) &&
            e.Key is Key.B or Key.N or Key.F or Key.S or Key.D or Key.R or Key.Z or Key.D0 or Key.D1 or Key.D2 or Key.D3 or Key.D4 or Key.D5)))
        {
            e.Handled = true;
            return;
        }
        // Ctrl+Z：在可编辑的输入框（含富文本编辑器）里是撤销输入，其他地方撤销最近一次删除、移动等操作
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control
            && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase { IsReadOnly: false } && _vm.CanUndo)
        {
            _vm.Undo();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.F3 || _vm.Pane != LibraryPane.Detail) return;
        if (_showMaterials) return;
        if (IsCompact) OpenSelection();
        e.Handled = DetailView.GoMatch(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (App.Current.IsExiting) return;
        e.Cancel = true;
        if (!_vm.ConfirmDiscardChanges()) return;
        SaveLayout();
        _vm.ReviewSession.Close();
        _vm.ClearUndo();
        Hide();
        App.Current.ShowTrayTipOnce();
    }
}
