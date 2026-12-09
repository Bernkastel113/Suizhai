using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Suizhai.Library;

namespace Suizhai.Ui;

/// <summary>
/// 侧栏。选中项由视图模型的 CurrentNav 决定：用户点了别的项时询问视图模型，
/// 视图模型拒绝（例如有没能保存的修改，或者点的是分组标题）就恢复原来的选中项。
/// 分类可以拖动：放在别的分类前后调整顺序，放在顶层分类中间变成它的子分类。
/// </summary>
public partial class LibrarySidebar : UserControl
{
    LibraryViewModel? _vm;
    bool _applying;
    internal event Action? NavigationActivated;

    public LibrarySidebar()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = DataContext as LibraryViewModel;
            if (_vm is not null) _vm.PropertyChanged += OnVmPropertyChanged;
            SyncSelection();
        };
    }

    void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryViewModel.CurrentNav)) SyncSelection();
    }

    void SyncSelection()
    {
        _applying = true;
        // 当前视图不在侧栏里（"全部来源"页）时，侧栏不选中任何一项
        var current = _vm?.CurrentNav;
        NavList.SelectedItem = current is not null && _vm!.NavItems.Contains(current) ? current : null;
        _applying = false;
    }

    void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applying || _vm is null || _vm.IsSyncing) return;
        if (NavList.SelectedItem is not NavItem item || !_vm.TrySelectNav(item)) SyncSelection();
        else NavigationActivated?.Invoke();
    }

    NavItem? ItemAt(DependencyObject? hit, out ListBoxItem? container)
    {
        container = hit is null ? null : ItemsControl.ContainerFromElement(NavList, hit) as ListBoxItem;
        return container?.DataContext as NavItem;
    }

    /// <summary>右键：来源（重命名、合并、拆分）、分类（新建子分类、重命名、移到、删除）、智能视图（修改、重命名、删除）。</summary>
    void OnRightClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || ItemAt(e.OriginalSource as DependencyObject, out var container) is not { } item || container is null) return;
        var entries = item.Kind switch
        {
            NavKind.Source when item.Source is { } source => _vm.SourceMenu(source),
            NavKind.Category => _vm.CategoryMenu(item),
            NavKind.SavedView => _vm.ViewMenu(item),
            NavKind.Tag => _vm.TagMenu(item),
            _ => [],
        };
        if (entries.Count == 0) return;
        LibraryMenus.Show(entries, container);
        e.Handled = true;
    }

    // ---------- 拖动分类 ----------

    Point _dragStart;
    NavItem? _dragItem;
    DropIndicatorAdorner? _indicator;
    ListBoxItem? _indicatorOn;
    LibraryViewModel.DropPosition _indicatorPosition;

    void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        _dragItem = null;
        if (ItemAt(e.OriginalSource as DependencyObject, out _) is { IsAction: false } nav && ReferenceEquals(nav, _vm?.CurrentNav))
            NavigationActivated?.Invoke();
        if (_vm is null || _vm.IsSidebarCollapsed) return;
        if (ItemAt(e.OriginalSource as DependencyObject, out _) is { Kind: NavKind.Category, IsInbox: false } item)
        {
            _dragItem = item;
            _dragStart = e.GetPosition(NavList);
        }
    }

    void OnDragMove(object sender, MouseEventArgs e)
    {
        if (_dragItem is null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(NavList) - _dragStart;
        if (Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        var item = _dragItem;
        _dragItem = null;
        DragDrop.DoDragDrop(NavList, new DataObject(typeof(NavItem), item), DragDropEffects.Move);
        ClearIndicator();
    }

    /// <summary>落点：上三分之一放在前面，下三分之一放在后面，中间放进去（变成子分类）。</summary>
    (NavItem Target, ListBoxItem Container, LibraryViewModel.DropPosition Position)? DropTarget(DragEventArgs e)
    {
        if (_vm is null || e.Data.GetData(typeof(NavItem)) is not NavItem dragged) return null;
        if (ItemAt(e.OriginalSource as DependencyObject, out var container) is not { } target || container is null) return null;
        var y = e.GetPosition(container).Y / Math.Max(1, container.ActualHeight);
        var position = y < 0.3 ? LibraryViewModel.DropPosition.Before
            : y > 0.7 ? LibraryViewModel.DropPosition.After
            : LibraryViewModel.DropPosition.Into;
        // 不能放进去的，中间按前后半边处理
        if (position == LibraryViewModel.DropPosition.Into && !_vm.CanDropCategory(dragged, target, position))
            position = y < 0.5 ? LibraryViewModel.DropPosition.Before : LibraryViewModel.DropPosition.After;
        return _vm.CanDropCategory(dragged, target, position) ? (target, container, position) : null;
    }

    /// <summary>从列表拖来的摘录：放到分类（移动）、标签（加标签）、星标、回收站上。</summary>
    (NavItem Target, ListBoxItem Container)? ExcerptDropTarget(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(LibraryViewModel.ExcerptDragFormat)) return null;
        if (ItemAt(e.OriginalSource as DependencyObject, out var container) is not { } target || container is null) return null;
        return LibraryViewModel.CanDropExcerpts(target) ? (target, container) : null;
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(LibraryViewModel.ExcerptDragFormat))
        {
            var excerptDrop = ExcerptDropTarget(e);
            e.Effects = excerptDrop is null ? DragDropEffects.None : DragDropEffects.Move;
            e.Handled = true;
            if (excerptDrop is not { } x) { ClearIndicator(); return; }
            if (_indicatorOn == x.Container) return;
            ClearIndicator();
            _indicator = DropIndicatorAdorner.Add(x.Container, LibraryViewModel.DropPosition.Into);
            (_indicatorOn, _indicatorPosition) = (x.Container, LibraryViewModel.DropPosition.Into);
            return;
        }
        // 不是我们自己的数据（例如从别的程序拖来的文件）：交给窗口处理
        if (!e.Data.GetDataPresent(typeof(NavItem))) return;
        var drop = DropTarget(e);
        e.Effects = drop is null ? DragDropEffects.None : DragDropEffects.Move;
        e.Handled = true;
        if (drop is not { } d) { ClearIndicator(); return; }
        if (_indicatorOn == d.Container && _indicatorPosition == d.Position) return;
        ClearIndicator();
        _indicator = DropIndicatorAdorner.Add(d.Container, d.Position);
        (_indicatorOn, _indicatorPosition) = (d.Container, d.Position);
    }

    void OnDragLeave(object sender, DragEventArgs e) => ClearIndicator();

    void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(LibraryViewModel.ExcerptDragFormat))
        {
            var target = ExcerptDropTarget(e);
            ClearIndicator();
            if (target is { } x && e.Data.GetData(LibraryViewModel.ExcerptDragFormat) is long[] ids) _vm?.DropExcerpts(ids, x.Target);
            e.Handled = true;
            return;
        }
        if (!e.Data.GetDataPresent(typeof(NavItem))) return;
        var drop = DropTarget(e);
        ClearIndicator();
        if (drop is { } d && e.Data.GetData(typeof(NavItem)) is NavItem dragged) _vm?.DropCategory(dragged, d.Target, d.Position);
        e.Handled = true;
    }

    void ClearIndicator()
    {
        _indicator?.Remove();
        _indicator = null;
        _indicatorOn = null;
    }
}
