using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using Suizhai.Core.Markup;

namespace Suizhai.Ui.Editor;

/// <summary>
/// 打 <c>[[</c> 引用别的摘录：在光标下面弹出摘录列表，接着打字就是搜索；↑↓ 选，回车或 Tab 插入，Esc 关闭。
/// 插入的引用在编辑器里显示成被引用那条的开头，整体删除。
/// </summary>
public sealed partial class MarkupEditor
{
    Popup? _refPopup;
    ListBox? _refList;

    /// <summary>补全列表开着（Esc、回车先给补全用）。</summary>
    public bool RefPopupOpen => _refPopup?.IsOpen == true;

    void InitRefCompletion()
    {
        TextChanged += (_, _) => { if (!_loading) UpdateRefPopup(); };
        PreviewKeyDown += OnRefKeyDown;
        LostKeyboardFocus += (_, _) => CloseRefPopup();
    }

    /// <summary>右键菜单"插入摘录引用"：打上 [[，弹出列表。</summary>
    public void BeginRef()
    {
        if (IsReadOnly) return;
        Focus();
        Change(() =>
        {
            Selection.Text = "[[";
            Selection.Select(Selection.End, Selection.End);
        });
    }

    /// <summary>光标前面（同一行）还没闭合的 [[ 之后打的字；没有返回 null。</summary>
    string? RefQuery()
    {
        if (RefSearch is null || IsReadOnly || !IsKeyboardFocusWithin || !Selection.IsEmpty || CaretParagraph is not { } p) return null;
        var before = new TextRange(p.ContentStart, CaretPosition).Text;
        before = before[(before.LastIndexOf('\n') + 1)..];
        var from = before.LastIndexOf("[[", StringComparison.Ordinal);
        if (from < 0 || before.Length - from > 40) return null;
        var between = before[(from + 2)..];
        return between.Contains(']') ? null : between;
    }

    void UpdateRefPopup()
    {
        if (RefQuery() is not { } query)
        {
            CloseRefPopup();
            return;
        }
        if (_refPopup is null)
        {
            _refList = new ListBox
            {
                MaxHeight = 280, Width = 380, BorderThickness = new Thickness(1), Padding = new Thickness(3), Focusable = false,
            };
            _refList.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "SoftListItem");
            _refList.SetResourceReference(BackgroundProperty, "SurfaceBrush");
            _refList.SetResourceReference(BorderBrushProperty, "ControlLineBrush");
            ScrollViewer.SetHorizontalScrollBarVisibility(_refList, ScrollBarVisibility.Disabled);
            _refList.PreviewMouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject hit && ItemsControl.ContainerFromElement(_refList, hit) is ListBoxItem item)
                {
                    _refList.SelectedItem = item;
                    AcceptRef();
                }
            };
            _refPopup = new Popup
            {
                Child = _refList, PlacementTarget = this, Placement = PlacementMode.Custom, StaysOpen = false, AllowsTransparency = true,
                CustomPopupPlacementCallback = (_, _, _) =>
                {
                    var rect = CaretPosition.GetCharacterRect(LogicalDirection.Forward);
                    var point = rect.IsEmpty ? new Point(8, 24) : new Point(rect.Left, rect.Bottom + 4);
                    return [new CustomPopupPlacement(point, PopupPrimaryAxis.Horizontal)];
                },
            };
        }
        var list = _refList!;
        list.Items.Clear();
        foreach (var (id, preview) in RefSearch!(query.Trim()))
        {
            var text = new TextBlock { Text = preview, TextTrimming = TextTrimming.CharacterEllipsis };
            list.Items.Add(new ListBoxItem { Content = text, Tag = (id, preview), Padding = new Thickness(10, 6, 10, 6), Focusable = false });
        }
        if (list.Items.Count == 0)
        {
            var empty = new TextBlock { Text = query.Trim().Length > 0 ? "没有找到，换个词试试" : "输入几个字搜索要引用的摘录", Margin = new Thickness(10, 6, 10, 6) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            list.Items.Add(new ListBoxItem { Content = empty, IsEnabled = false });
        }
        else list.SelectedIndex = 0;
        _refPopup.IsOpen = true;
        // 让弹出位置跟着光标重新计算
        _refPopup.HorizontalOffset += 0.01;
        _refPopup.HorizontalOffset -= 0.01;
    }

    void OnRefKeyDown(object sender, KeyEventArgs e)
    {
        if (!RefPopupOpen || _refList is not { } list) return;
        switch (e.Key)
        {
            case Key.Down:
                list.SelectedIndex = Math.Min(list.Items.Count - 1, list.SelectedIndex + 1);
                break;
            case Key.Up:
                list.SelectedIndex = Math.Max(0, list.SelectedIndex - 1);
                break;
            case Key.Enter or Key.Tab when list.SelectedItem is ListBoxItem { Tag: not null }:
                AcceptRef();
                break;
            case Key.Escape:
                CloseRefPopup();
                break;
            default:
                return;
        }
        if (list.SelectedItem is not null) list.ScrollIntoView(list.SelectedItem);
        e.Handled = true;
    }

    void AcceptRef()
    {
        if (_refList?.SelectedItem is not ListBoxItem { Tag: (long id, string preview) } || RefQuery() is not { } query) return;
        var caret = CaretPosition;
        var start = Back(caret, query.Length + 2);
        CloseRefPopup();
        if (start is null) return;
        var raw = ExcerptRefs.Format(id, preview);
        raw = raw.Length > 4 && raw.StartsWith("[[", StringComparison.Ordinal) ? raw[2..^2] : raw;
        Change(() =>
        {
            var range = new TextRange(start, caret) { Text = "" };
            var link = EditorDocument.NewRef(raw, RefLabel?.Invoke(raw) ?? raw, _style);
            InsertInline(link, range.Start.GetInsertionPosition(LogicalDirection.Forward));
            CaretPosition = link.ElementEnd;
        });
        Focus();
    }

    void CloseRefPopup()
    {
        if (_refPopup is not null) _refPopup.IsOpen = false;
    }
}
