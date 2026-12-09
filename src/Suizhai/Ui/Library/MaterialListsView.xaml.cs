using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using Suizhai.Core;
using Suizhai.Core.Export;
using Suizhai.Core.Markup;
using Suizhai.Core.Storage;
using Suizhai.Library;

namespace Suizhai.Ui;

public partial class MaterialListsView : UserControl
{
    sealed record Entry(long Id, string IndexLabel, string Preview, string Meta, int WordCount, bool InTrash)
    {
        public bool CanOpen => !InTrash;
    }

    const string DragFormat = "Suizhai.MaterialEntryId";

    readonly AppServices _services;
    readonly ILibraryUi _ui;
    bool _loading;
    Point _dragStart;
    Entry? _dragEntry;
    DropIndicatorAdorner? _indicator;
    ListBoxItem? _indicatorOn;
    LibraryViewModel.DropPosition _indicatorPos;

    MaterialListStore Store => _services.MaterialLists;
    MaterialList? CurrentList => ListsBox.SelectedItem as MaterialList;
    Entry? CurrentEntry => EntriesBox.SelectedItem as Entry;
    internal event Action<long>? OpenExcerptRequested;

    internal MaterialListsView(AppServices services, ILibraryUi ui)
    {
        _services = services;
        _ui = ui;
        InitializeComponent();
    }

    internal void Refresh() => Run(() => ReloadLists(CurrentList?.Id));

    void ReloadLists(long? selectId = null)
    {
        var lists = Store.List();
        _loading = true;
        try
        {
            ListsBox.ItemsSource = lists;
            ListsBox.SelectedItem = lists.FirstOrDefault(x => x.Id == selectId) ?? lists.FirstOrDefault();
        }
        finally { _loading = false; }
        ReloadEntries();
    }

    void ReloadEntries(long? selectId = null)
    {
        var rows = new List<Entry>();
        var activeTexts = new System.Text.StringBuilder();
        if (CurrentList is { } list)
        {
            var idx = 1;
            foreach (var member in Store.Entries(list.Id))
            {
                if (_services.Excerpts.Get(member.ExcerptId) is not { } excerpt) continue;
                var plain = LiteMarkdown.ToPlainText(excerpt.Body);
                var preview = TextUtil.Preview(plain, 120);
                var source = SourceNames.Display(excerpt.SourceTitle, excerpt.SourceApp, excerpt.SourceUrl);
                var words = plain.Length;
                if (!member.InTrash)
                {
                    if (activeTexts.Length > 0) activeTexts.Append('\n');
                    activeTexts.Append(plain);
                }
                var countText = TextUtil.FormatWordCount(plain);
                var meta = member.InTrash ? $"回收站 · {source}" : countText.Length > 0 ? $"{source} · 约 {countText}" : source;
                rows.Add(new(excerpt.Id, idx.ToString("D2"), preview.Length == 0 ? "（图片摘录）" : preview, meta, words, member.InTrash));
                idx++;
            }
        }
        EntriesBox.ItemsSource = rows;
        EntriesBox.SelectedItem = rows.FirstOrDefault(row => row.Id == selectId) ?? rows.FirstOrDefault();
        if (EntriesBox.SelectedItem is { } selected) EntriesBox.ScrollIntoView(selected);
        ListTitle.Text = CurrentList?.Name ?? "还没有素材清单";
        var totalText = TextUtil.FormatWordCount(activeTexts.ToString());
        EntryCount.Text = CurrentList is null ? "" : totalText.Length > 0 ? $"{rows.Count} 条素材 · 约 {totalText}" : $"{rows.Count} 条素材";
        EntryCount.Visibility = CurrentList is null ? Visibility.Collapsed : Visibility.Visible;
        DragHint.Visibility = rows.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = CurrentList is null ? "新建一份清单，收集不同来源的摘录。" : "打开一条摘录，点「加入清单」把它收进来。";
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CopyButton.IsEnabled = rows.Any(row => !row.InTrash);
        ManageButton.IsEnabled = CurrentList is not null;
        UpdateEntryActions();
    }

    void UpdateEntryActions()
    {
        OpenButton.IsEnabled = CurrentEntry is { InTrash: false };
    }

    void OnListChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) Run(() => ReloadEntries());
    }

    void OnEntryChanged(object sender, SelectionChangedEventArgs e) => UpdateEntryActions();

    void OnNew(object sender, RoutedEventArgs e)
    {
        if (TextPromptWindow.Ask(Window.GetWindow(this), "新建素材清单", "清单名称") is { } name)
            Run(() => ReloadLists(Store.Create(name)));
    }

    void OnManage(object sender, RoutedEventArgs e) =>
        LibraryMenus.Show([new("重命名", Rename), new("删除清单", Delete)], (FrameworkElement)sender);

    void Rename()
    {
        if (CurrentList is not { } list || TextPromptWindow.Ask(Window.GetWindow(this), "重命名清单", "清单名称", list.Name) is not { } name) return;
        Run(() => { Store.Rename(list.Id, name); ReloadLists(list.Id); });
    }

    void Delete()
    {
        if (CurrentList is not { } list || MessageBox.Show(Window.GetWindow(this), $"删除「{list.Name}」？清单里的摘录会留在摘录库。",
             "删除素材清单", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Run(() => { Store.Delete(list.Id); ReloadLists(); });
    }

    // ---------- 悬停行内微操作 + 键盘 Alt+上下 ----------

    static Entry? TagEntry(object sender) => (sender as FrameworkElement)?.Tag as Entry;

    void OnInlineOpen(object sender, RoutedEventArgs e)
    {
        if (TagEntry(sender) is { InTrash: false } entry) OpenExcerptRequested?.Invoke(entry.Id);
    }

    void OnInlineUp(object sender, RoutedEventArgs e)
    {
        if (TagEntry(sender) is { } entry) MoveEntry(entry.Id, -1);
    }

    void OnInlineDown(object sender, RoutedEventArgs e)
    {
        if (TagEntry(sender) is { } entry) MoveEntry(entry.Id, 1);
    }

    void OnInlineRemove(object sender, RoutedEventArgs e)
    {
        if (CurrentList is not { } list || TagEntry(sender) is not { } entry) return;
        Run(() => { Store.Remove(list.Id, entry.Id); ReloadEntries(); StatusText.Text = "已从当前清单移出。"; });
    }

    void MoveEntry(long excerptId, int direction)
    {
        if (CurrentList is not { } list) return;
        Run(() => { Store.Move(list.Id, excerptId, direction); ReloadEntries(excerptId); });
    }

    void OnEntriesKeyDown(object sender, KeyEventArgs e)
    {
        if (CurrentEntry is not { } entry) return;
        if (Keyboard.Modifiers == ModifierKeys.Alt && e.Key == Key.Up)
        {
            MoveEntry(entry.Id, -1);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.Key == Key.Down)
        {
            MoveEntry(entry.Id, 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && CurrentList is { } list)
        {
            Run(() => { Store.Remove(list.Id, entry.Id); ReloadEntries(); });
            e.Handled = true;
        }
    }

    // ---------- 直接鼠标拖拽重排 ----------

    static bool IsInsideButton(object source)
    {
        for (var cur = source as DependencyObject; cur is not null; cur = VisualTreeHelper.GetParent(cur))
            if (cur is ButtonBase) return true;
        return false;
    }

    Entry? EntryAt(object source, out ListBoxItem? container)
    {
        container = source is DependencyObject hit ? ItemsControl.ContainerFromElement(EntriesBox, hit) as ListBoxItem : null;
        return container?.DataContext as Entry;
    }

    void OnEntryMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragEntry = null;
        if (IsInsideButton(e.OriginalSource)) return;
        _dragEntry = EntryAt(e.OriginalSource, out _);
        _dragStart = e.GetPosition(EntriesBox);
    }

    void OnEntryMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragEntry is null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(EntriesBox) - _dragStart;
        if (Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        var dragged = _dragEntry;
        _dragEntry = null;
        var data = new DataObject();
        data.SetData(DragFormat, dragged.Id);
        DragDrop.DoDragDrop(EntriesBox, data, DragDropEffects.Move);
        ClearIndicator();
    }

    void OnEntryDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DragFormat)) { e.Effects = DragDropEffects.None; return; }
        var target = EntryAt(e.OriginalSource, out var container);
        if (target is null || container is null || e.Data.GetData(DragFormat) is not long draggedId || draggedId == target.Id)
        {
            e.Effects = DragDropEffects.None;
            ClearIndicator();
            e.Handled = true;
            return;
        }
        var y = e.GetPosition(container).Y / Math.Max(1, container.ActualHeight);
        var pos = y < 0.5 ? LibraryViewModel.DropPosition.Before : LibraryViewModel.DropPosition.After;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        if (_indicatorOn == container && _indicatorPos == pos) return;
        ClearIndicator();
        _indicator = DropIndicatorAdorner.Add(container, pos);
        (_indicatorOn, _indicatorPos) = (container, pos);
    }

    void OnEntryDragLeave(object sender, DragEventArgs e) => ClearIndicator();

    void OnEntryDrop(object sender, DragEventArgs e)
    {
        ClearIndicator();
        if (CurrentList is not { } list || !e.Data.GetDataPresent(DragFormat) || e.Data.GetData(DragFormat) is not long draggedId) return;
        if (EntryAt(e.OriginalSource, out var container) is not { } target || container is null || draggedId == target.Id) return;
        if (EntriesBox.ItemsSource is not IReadOnlyList<Entry> rows) return;
        var fromIdx = -1;
        var toIdx = -1;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Id == draggedId) fromIdx = i;
            if (rows[i].Id == target.Id) toIdx = i;
        }
        if (fromIdx < 0 || toIdx < 0) return;
        var after = e.GetPosition(container).Y / Math.Max(1, container.ActualHeight) >= 0.5;
        var insertIdx = after ? toIdx + 1 : toIdx;
        if (fromIdx < insertIdx) insertIdx--;
        insertIdx = Math.Clamp(insertIdx, 0, rows.Count - 1);
        e.Handled = true;
        if (insertIdx == fromIdx) return;
        Run(() =>
        {
            Store.MoveTo(list.Id, draggedId, insertIdx);
            ReloadEntries(draggedId);
            StatusText.Text = "已更新素材排列顺序。";
        });
    }

    void ClearIndicator()
    {
        _indicator?.Remove();
        _indicator = null;
        _indicatorOn = null;
    }

    void OnEntryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource)) return;
        if (e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(EntriesBox, origin) is ListBoxItem)
            OpenSelected();
    }

    void OnOpen(object sender, RoutedEventArgs e) => OpenSelected();

    void OpenSelected()
    {
        if (CurrentEntry is not { InTrash: false } entry) return;
        OpenExcerptRequested?.Invoke(entry.Id);
    }

    void OnCopy(object sender, RoutedEventArgs e)
    {
        if (CurrentList is not { } list) return;
        Run(() =>
        {
            var excerpts = Store.Entries(list.Id).Where(row => !row.InTrash)
                .Select(row => _services.Excerpts.Get(row.ExcerptId)).OfType<Excerpt>()
                .Where(e => e.DeletedAt is null).ToList();
            if (excerpts.Count == 0)
            {
                StatusText.Text = "清单里没有可复制的摘录。";
                return;
            }
            var images = _services.Attachments.All()
                .GroupBy(a => a.ExcerptId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(a => a.FileName).ToList());
            if (!_ui.SetClipboard(MarkdownExporter.FormatMaterialList(list.Name, excerpts,
                    id => images.TryGetValue(id, out var listImages) ? listImages : [])))
                throw new InvalidOperationException("无法写入剪贴板，请稍后再试。");
            StatusText.Text = $"已按清单顺序复制 {excerpts.Count} 条摘录为 Markdown。";
        });
    }

    void Run(Action action)
    {
        StatusText.Text = "";
        try { action(); }
        catch (Exception ex) when (ex is InvalidOperationException or SqliteException)
        {
            _services.Log.Event("material-list", ex.GetType().Name);
            StatusText.Text = ex is SqliteException ? "无法访问素材清单，请稍后再试。" : ex.Message;
        }
    }
}
