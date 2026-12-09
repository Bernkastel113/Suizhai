using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Suizhai.Core;

namespace Suizhai.Ui;

/// <summary>"关联摘录"：搜索并选一条摘录（搜索写法和摘录库一样）。不输入时列出最近保存的。</summary>
internal sealed class ExcerptPickerWindow : Window
{
    readonly AppServices _services;
    readonly long? _exclude;
    readonly TextBox _search;
    readonly ListBox _list;
    readonly Button _ok;
    readonly DispatcherTimer _timer;

    ExcerptPickerWindow(AppServices services, string title, long? exclude)
    {
        _services = services;
        _exclude = exclude;
        Title = title;
        Width = 560;
        Height = 560;
        MinHeight = 360;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 14;
        SetResourceReference(BackgroundProperty, "PageBrush");
        SetResourceReference(ForegroundProperty, "InkBrush");

        _search = new TextBox { Margin = new Thickness(0, 0, 0, 8) };
        Placeholder.SetText(_search, "搜索要关联的摘录（正文、备注、标签、来源）");
        _list = new ListBox
        {
            BorderThickness = new Thickness(1),
            ItemContainerStyle = (Style)Application.Current.FindResource("SoftListItem"),
            Padding = new Thickness(4),
        };
        _list.SetResourceReference(BorderBrushProperty, "LineBrush");
        _list.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _timer.Tick += (_, _) => { _timer.Stop(); Fill(); };
        _search.TextChanged += (_, _) => { _timer.Stop(); _timer.Start(); };
        _search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && _list.Items.Count > 0)
            {
                _list.SelectedIndex = Math.Max(0, _list.SelectedIndex);
                (_list.ItemContainerGenerator.ContainerFromIndex(_list.SelectedIndex) as ListBoxItem)?.Focus();
                e.Handled = true;
            }
        };
        _list.SelectionChanged += (_, _) => _ok!.IsEnabled = _list.SelectedItem is not null;
        _list.MouseDoubleClick += (_, _) => { if (_list.SelectedItem is not null) DialogResult = true; };

        _ok = new Button
        {
            Content = "关联", IsDefault = true, IsEnabled = false, Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)Application.Current.FindResource("PrimaryButton"),
        };
        _ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 6, 16, 6) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(_ok);

        var root = new DockPanel { Margin = new Thickness(18, 16, 18, 16) };
        DockPanel.SetDock(_search, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(_search);
        root.Children.Add(buttons);
        root.Children.Add(_list);
        Content = root;

        Fill();
        Loaded += (_, _) => { _search.Focus(); Keyboard.Focus(_search); };
    }

    void Fill()
    {
        IReadOnlyList<ExcerptSummary> items;
        try { items = _services.Excerpts.Query(new ExcerptFilter { Search = _search.Text.Trim(), Limit = 60 }); }
        catch (Exception) { items = []; }
        _list.Items.Clear();
        foreach (var e in items.Where(e => e.Id != _exclude))
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = e.Preview.Length > 0 ? e.Preview : e.Thumbnail is not null ? "（图片）" : "（空白）",
                TextWrapping = TextWrapping.Wrap, MaxHeight = 44, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var meta = new TextBlock
            {
                Text = string.Join(" · ", new[] { Library.LibraryFormat.Time(e.CreatedAt), e.CategoryName, e.SourceTitle }.Where(s => s.Length > 0)),
                FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
            };
            meta.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            panel.Children.Add(meta);
            _list.Items.Add(new ListBoxItem { Content = panel, Tag = e.Id });
        }
        if (_list.Items.Count > 0 && _search.Text.Trim().Length > 0) _list.SelectedIndex = 0;
    }

    /// <summary>选一条摘录；取消返回 null。</summary>
    public static long? Pick(Window owner, AppServices services, string title, long? exclude)
    {
        var dialog = new ExcerptPickerWindow(services, title, exclude) { Owner = owner };
        return dialog.ShowDialog() == true && dialog._list.SelectedItem is ListBoxItem { Tag: long id } ? id : null;
    }
}
