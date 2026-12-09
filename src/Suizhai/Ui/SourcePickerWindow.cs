using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Suizhai.Core;

namespace Suizhai.Ui;

/// <summary>
/// "合并到其他来源"：从全部来源里选一个目标。名称相同或相近的（多半是同一篇文章被分成了两个来源）排在最前，可以搜索。
/// </summary>
internal sealed class SourcePickerWindow : Window
{
    readonly SourceGroup _from;
    readonly IReadOnlyList<SourceGroup> _all;
    readonly TextBox _search;
    readonly ListBox _list;
    readonly Button _ok;

    SourcePickerWindow(SourceGroup from, IReadOnlyList<SourceGroup> all)
    {
        _from = from;
        _all = all.Where(g => g.Key != from.Key).ToList();
        Title = "合并到其他来源";
        Width = 520;
        Height = 560;
        MinHeight = 380;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 14;
        SetResourceReference(BackgroundProperty, "PageBrush");
        SetResourceReference(ForegroundProperty, "InkBrush");

        var intro = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        intro.Inlines.Add(new System.Windows.Documents.Run("把「"));
        intro.Inlines.Add(new System.Windows.Documents.Run(from.DisplayTitle) { FontWeight = FontWeights.SemiBold });
        intro.Inlines.Add(new System.Windows.Documents.Run($"」的 {from.Count} 条摘录合并到："));

        _search = new TextBox { Margin = new Thickness(0, 0, 0, 8) };
        Placeholder.SetText(_search, "搜索来源名称");
        _list = new ListBox
        {
            BorderThickness = new Thickness(1),
            ItemContainerStyle = (Style)Application.Current.FindResource("SoftListItem"),
            Padding = new Thickness(4),
        };
        _list.SetResourceReference(BorderBrushProperty, "LineBrush");
        _list.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _search.TextChanged += (_, _) => Fill();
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

        var note = new TextBlock
        {
            Text = "合并后，以后从这个来源新存的摘录也会自动归到目标来源，显示目标的名称。想撤销，在目标来源的菜单里选“拆分”。",
            Style = (Style)Application.Current.FindResource("FieldLabel"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 14),
        };

        _ok = new Button
        {
            Content = "合并", IsDefault = true, IsEnabled = false, Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)Application.Current.FindResource("PrimaryButton"),
        };
        _ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 6, 16, 6) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(_ok);

        var root = new DockPanel { Margin = new Thickness(18, 16, 18, 16) };
        DockPanel.SetDock(intro, Dock.Top);
        DockPanel.SetDock(_search, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        DockPanel.SetDock(note, Dock.Bottom);
        root.Children.Add(intro);
        root.Children.Add(_search);
        root.Children.Add(buttons);
        root.Children.Add(note);
        root.Children.Add(_list);
        Content = root;

        Fill();
        Loaded += (_, _) => { _search.Focus(); Keyboard.Focus(_search); };
    }

    /// <summary>名称相同的排最前，互相包含的其次，然后按最近摘录的时间。</summary>
    int Score(SourceGroup g)
    {
        var a = _from.AutoTitle;
        var b = g.AutoTitle;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase) || string.Equals(_from.DisplayTitle, g.DisplayTitle, StringComparison.OrdinalIgnoreCase)) return 0;
        if (a.Length >= 2 && b.Length >= 2 && (a.Contains(b, StringComparison.OrdinalIgnoreCase) || b.Contains(a, StringComparison.OrdinalIgnoreCase))) return 1;
        return 2;
    }

    void Fill()
    {
        var query = _search.Text.Trim();
        var items = _all
            .Where(g => query.Length == 0 || g.DisplayTitle.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || g.Url.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(Score).ThenByDescending(g => g.LastAt)
            .Take(200)
            .ToList();
        _list.Items.Clear();
        foreach (var g in items)
        {
            var meta = string.Join(" · ", new[]
            {
                $"{g.Count} 条", g.App, g.LastAt.ToLocalTime().ToString("yyyy-M-d", CultureInfo.InvariantCulture),
                Score(g) == 0 ? "名称相同" : "",
            }.Where(s => s.Length > 0));
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = g.DisplayTitle, TextTrimming = TextTrimming.CharacterEllipsis });
            panel.Children.Add(MutedLine(meta, new Thickness(0, 3, 0, 0)));
            if (g.Url.Length > 0)
                panel.Children.Add(MutedLine(g.Url, new Thickness(0)));
            _list.Items.Add(new ListBoxItem { Content = panel, Tag = g, ToolTip = g.Url.Length > 0 ? g.Url : null });
        }
        // 搜索时，或者第一项名称相同（多半就是要合并的那个）时，预先选中第一项，直接按回车就能合并
        if (_list.Items.Count > 0 && (query.Length > 0 || Score(items[0]) == 0)) _list.SelectedIndex = 0;
    }

    static TextBlock MutedLine(string text, Thickness margin)
    {
        var line = new TextBlock { Text = text, FontSize = 12, Margin = margin, TextTrimming = TextTrimming.CharacterEllipsis };
        line.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return line;
    }

    /// <summary>选一个合并目标；取消返回 null。</summary>
    public static SourceGroup? Pick(Window owner, SourceGroup from, IReadOnlyList<SourceGroup> all)
    {
        var dialog = new SourcePickerWindow(from, all) { Owner = owner };
        return dialog.ShowDialog() == true && dialog._list.SelectedItem is ListBoxItem { Tag: SourceGroup target } ? target : null;
    }
}
