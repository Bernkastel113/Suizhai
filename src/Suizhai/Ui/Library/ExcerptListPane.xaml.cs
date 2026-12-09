using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Suizhai.Library;

namespace Suizhai.Ui;

/// <summary>
/// 中间一栏。列表的选中项双向同步：用户点选时上报给视图模型，视图模型改选中项时（<see cref="ApplySelection"/>）照着改。
/// </summary>
public partial class ExcerptListPane : UserControl
{
    bool _applying;

    LibraryViewModel? _vm;

    public ExcerptListPane()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = DataContext as LibraryViewModel;
            if (_vm is not null) _vm.PropertyChanged += OnVmPropertyChanged;
            SetItems();
        };
    }

    LibraryViewModel? Vm => _vm;

    void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryViewModel.Items)) SetItems();
    }

    /// <summary>
    /// 列表内容：按日期分组时包一层分组视图，组名来自 ExcerptItem.Group。
    /// 这一步发生在视图模型同步列表期间（IsSyncing），列表的选择变化不会被当成用户操作。
    /// </summary>
    void SetItems()
    {
        var items = _vm?.Items ?? [];
        if (_vm is { IsGrouped: true })
        {
            var view = new System.Windows.Data.ListCollectionView(items.ToList());
            view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(ExcerptItem.Group)));
            ExcerptList.ItemsSource = view;
        }
        else ExcerptList.ItemsSource = items;
    }

    // ---------- 拖动摘录到侧栏 ----------

    Point _dragStart;
    ExcerptItem? _dragItem;

    /// <summary>按下时在一个已经多选的条目上：先不改变选择（否则会只剩这一条），松开时没有拖动再改。</summary>
    bool _deferredSelect;

    ExcerptItem? ExcerptAt(object source) =>
        (source is DependencyObject hit ? ItemsControl.ContainerFromElement(ExcerptList, hit) as ListBoxItem : null)?.DataContext as ExcerptItem;

    static bool IsInsideButton(object source)
    {
        for (var cur = source as DependencyObject; cur is not null; cur = System.Windows.Media.VisualTreeHelper.GetParent(cur))
            if (cur is ButtonBase) return true;
        return false;
    }

    void OnListMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource))
        {
            _dragItem = null;
            _deferredSelect = false;
            return;
        }
        _dragItem = ExcerptAt(e.OriginalSource);
        _dragStart = e.GetPosition(ExcerptList);
        _deferredSelect = false;
        if (_dragItem is not null && Keyboard.Modifiers == ModifierKeys.None && ExcerptList.SelectedItems.Count > 1
            && ExcerptList.SelectedItems.Contains(_dragItem))
        {
            _deferredSelect = true;
            e.Handled = true;
        }
    }

    void OnListMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragItem is null || e.LeftButton != MouseButtonState.Pressed || Vm is not { } vm) return;
        var delta = e.GetPosition(ExcerptList) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var ids = vm.DragIds(_dragItem.Id);
        _dragItem = null;
        _deferredSelect = false;
        if (ids.Count == 0) return;
        var data = new DataObject();
        data.SetData(LibraryViewModel.ExcerptDragFormat, ids.ToArray());
        DragDrop.DoDragDrop(ExcerptList, data, DragDropEffects.Move);
    }

    void OnListMouseUp(object sender, MouseButtonEventArgs e)
    {
        // 按下时推迟的选择：没有拖动，就是普通的单击，只选这一条
        if (_deferredSelect && _dragItem is { } item) ExcerptList.SelectedItem = item;
        if (_dragItem is { } row && Keyboard.Modifiers == ModifierKeys.None && ExcerptList.SelectedItems.Contains(row))
            OpenSelectionRequested?.Invoke();
        _deferredSelect = false;
        _dragItem = null;
    }

    // ---------- "全部来源"页 ----------

    SourceCard? CardAt(object source) =>
        (source is DependencyObject hit ? ItemsControl.ContainerFromElement(SourceList, hit) as ListBoxItem : null)?.DataContext as SourceCard;

    void OnSourceCardClick(object sender, MouseButtonEventArgs e)
    {
        if (Vm is { } vm && CardAt(e.OriginalSource) is { } card) vm.OpenSourceCard(card);
    }

    void OnSourceCardRightClick(object sender, MouseButtonEventArgs e)
    {
        if (Vm is not { } vm || CardAt(e.OriginalSource) is not { } card) return;
        var container = (ListBoxItem)SourceList.ItemContainerGenerator.ContainerFromItem(card);
        LibraryMenus.Show(vm.SourceMenu(card.Source), container);
        e.Handled = true;
    }

    void OnSourceCardKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Vm is { } vm && SourceList.SelectedItem is SourceCard card)
        {
            vm.OpenSourceCard(card);
            e.Handled = true;
        }
    }

    public event Action? OpenSelectionRequested;

    /// <summary>视图模型改了选中项。</summary>
    public void ApplySelection(IReadOnlyList<long> ids)
    {
        _applying = true;
        try
        {
            IEnumerable<ExcerptItem> items = Vm?.Items ?? [];
            if (ids.Count == 1)
            {
                // 单选用 SelectedItem，Shift+点击时以它为起点
                ExcerptList.SelectedItem = items.FirstOrDefault(r => r.Id == ids[0]);
            }
            else
            {
                ExcerptList.SelectedItems.Clear();
                var wanted = ids.ToHashSet();
                foreach (var row in items.Where(r => wanted.Contains(r.Id))) ExcerptList.SelectedItems.Add(row);
            }
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>把这条摘录滚到视野里，列表获得焦点。</summary>
    public void Reveal(long id)
    {
        var row = Vm?.Items.FirstOrDefault(r => r.Id == id);
        if (row is null) return;
        ExcerptList.ScrollIntoView(row);
        (ExcerptList.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem)?.Focus();
    }

    public bool FocusSelection()
    {
        if (ExcerptList.Items.Count == 0) return false;
        if (ExcerptList.SelectedIndex < 0) ExcerptList.SelectedIndex = 0;
        ExcerptList.ScrollIntoView(ExcerptList.SelectedItem);
        ExcerptList.UpdateLayout();
        return (ExcerptList.ItemContainerGenerator.ContainerFromItem(ExcerptList.SelectedItem) as ListBoxItem)?.Focus() == true;
    }

    void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applying || Vm is not { IsSyncing: false } vm) return;
        vm.OnViewSelectionChanged(ExcerptList.SelectedItems.Cast<ExcerptItem>().Select(r => r.Id).ToList());
    }

    void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (e.Key == Key.Delete && ExcerptList.SelectedItems.Count > 0)
        {
            vm.DeleteSelection();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && ExcerptList.SelectedItems.Count > 0)
        {
            OpenSelectionRequested?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = vm.ClearMultiSelection();
        }
    }

    void OnListMenu(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var items = new List<MenuEntry>();
        if (vm.CurrentNav is { Kind: NavKind.Source, Source: { } source })
            items.Add(new("整理当前来源", () => { }, Children: vm.SourceMenu(source)));
        if (!vm.IsSourceIndex)
            items.Add(new("排序与分组", () => { }, Children: vm.SortMenu()));
        items.Add(new("导入与导出", () => { }, Children: vm.ExportMenu()));
        if (vm.CanSaveView)
            items.Add(new("将搜索保存为智能视图", () => vm.SaveSearchAsViewCommand.Execute(null)));
        if (vm.CanEmptyTrash)
            items.Add(new("清空回收站", () => vm.EmptyTrashCommand.Execute(null), SeparatorBefore: true));
        LibraryMenus.Show(items, (FrameworkElement)sender);
    }
}
