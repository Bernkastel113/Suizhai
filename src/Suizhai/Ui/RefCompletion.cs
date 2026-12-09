using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Suizhai.Core.Markup;

namespace Suizhai.Ui;

/// <summary>
/// 在输入框里打 <c>[[</c>：在光标下面弹出摘录列表，接着打字就是搜索；↑↓ 选、回车或 Tab 插入 <c>[[#编号 开头]]</c>，Esc 关闭。
/// </summary>
internal sealed class RefCompletion
{
    readonly TextBox _box;
    readonly Func<string, IReadOnlyList<(long Id, string Preview)>> _search;
    readonly Popup _popup;
    readonly ListBox _list;
    int _start = -1;

    RefCompletion(TextBox box, Func<string, IReadOnlyList<(long Id, string Preview)>> search)
    {
        _box = box;
        _search = search;
        _list = new ListBox
        {
            MaxHeight = 280, Width = 380, BorderThickness = new Thickness(1), Padding = new Thickness(3), Focusable = false,
        };
        _list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "SoftListItem");
        _list.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush");
        _list.SetResourceReference(Control.BorderBrushProperty, "ControlLineBrush");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject hit && ItemsControl.ContainerFromElement(_list, hit) is ListBoxItem item)
            {
                _list.SelectedItem = item;
                Accept();
            }
        };
        _popup = new Popup
        {
            Child = _list, PlacementTarget = box, Placement = PlacementMode.Custom, StaysOpen = false, AllowsTransparency = true,
            CustomPopupPlacementCallback = (_, _, _) =>
            {
                var rect = _box.GetRectFromCharacterIndex(Math.Clamp(_box.CaretIndex, 0, _box.Text.Length));
                var point = rect.IsEmpty ? new Point(8, 24) : new Point(rect.Left, rect.Bottom + 4);
                return [new CustomPopupPlacement(point, PopupPrimaryAxis.Horizontal)];
            },
        };
        _popup.Closed += (_, _) =>
        {
            Open.Remove(_box);
            _start = -1;
        };
        box.TextChanged += (_, _) => Update();
        box.PreviewKeyDown += OnKeyDown;
        box.LostKeyboardFocus += (_, _) => Close();
        box.Unloaded += (_, _) => Close();
    }

    public static void Attach(TextBox box, Func<string, IReadOnlyList<(long Id, string Preview)>> search) => _ = new RefCompletion(box, search);

    static readonly HashSet<TextBox> Open = [];

    /// <summary>这个输入框的补全列表开着（输入框自己的 Esc、回车处理应该让给补全）。</summary>
    public static bool IsOpenFor(TextBox box) => Open.Contains(box);

    /// <summary>光标前面最近的、还没闭合的 [[（同一行里），返回它的位置；没有返回 -1。</summary>
    int OpenBracket()
    {
        var caret = _box.CaretIndex;
        var text = _box.Text;
        if (caret < 2 || caret > text.Length) return -1;
        var from = text.LastIndexOf("[[", caret - 1, StringComparison.Ordinal);
        if (from < 0 || caret - from > 40) return -1;
        var between = text[(from + 2)..caret];
        return between.Contains('\n') || between.Contains(']') || between.Contains("[[") ? -1 : from;
    }

    void Update()
    {
        if (_box.IsReadOnly || !_box.IsKeyboardFocused)
        {
            Close();
            return;
        }
        _start = OpenBracket();
        if (_start < 0)
        {
            Close();
            return;
        }
        var query = _box.Text[(_start + 2).._box.CaretIndex].Trim();
        var results = _search(query);
        _list.Items.Clear();
        foreach (var (id, preview) in results)
        {
            var text = new TextBlock { Text = preview, TextTrimming = TextTrimming.CharacterEllipsis };
            _list.Items.Add(new ListBoxItem { Content = text, Tag = (id, preview), Padding = new Thickness(10, 6, 10, 6), Focusable = false });
        }
        if (_list.Items.Count == 0)
        {
            var empty = new TextBlock { Text = query.Length > 0 ? "没有找到，换个词试试" : "输入几个字搜索要引用的摘录", Margin = new Thickness(10, 6, 10, 6) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            _list.Items.Add(new ListBoxItem { Content = empty, IsEnabled = false });
        }
        else _list.SelectedIndex = 0;
        _popup.IsOpen = true;
        Open.Add(_box);
        _popup.HorizontalOffset += 0.01;   // 让弹出位置跟着光标重新计算
        _popup.HorizontalOffset -= 0.01;
    }

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (!_popup.IsOpen) return;
        switch (e.Key)
        {
            case Key.Down:
                _list.SelectedIndex = Math.Min(_list.Items.Count - 1, _list.SelectedIndex + 1);
                break;
            case Key.Up:
                _list.SelectedIndex = Math.Max(0, _list.SelectedIndex - 1);
                break;
            case Key.Enter or Key.Tab when _list.SelectedItem is ListBoxItem { Tag: not null }:
                Accept();
                break;
            case Key.Escape:
                Close();
                break;
            default:
                return;
        }
        if (_list.SelectedItem is not null) _list.ScrollIntoView(_list.SelectedItem);
        e.Handled = true;
    }

    void Accept()
    {
        if (_list.SelectedItem is not ListBoxItem { Tag: (long id, string preview) } || _start < 0) return;
        var caret = _box.CaretIndex;
        var reference = ExcerptRefs.Format(id, preview);
        Close();
        _box.Select(_start, caret - _start);
        _box.SelectedText = reference;
        _box.CaretIndex = _start + reference.Length;
        _box.Focus();
    }

    void Close()
    {
        _popup.IsOpen = false;
        Open.Remove(_box);
        _start = -1;
    }
}
