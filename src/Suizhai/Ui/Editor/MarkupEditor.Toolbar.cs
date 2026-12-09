using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Suizhai.Ui.Editor;

/// <summary>选中文字后在上方出现的小工具条：加粗、斜体、删除线、划重点、代码、链接、段落。</summary>
public sealed partial class MarkupEditor
{
    Popup? _toolbar;
    DispatcherTimer? _toolbarTimer;
    bool _mouseSelecting;

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        _mouseSelecting = false;
        ScheduleToolbar();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _mouseSelecting = true;
        HideToolbar();
        base.OnMouseLeftButtonDown(e);
    }

    void OnSelectionMoved()
    {
        if (Selection.IsEmpty) HideToolbar();
        else if (!_mouseSelecting) ScheduleToolbar();
    }

    /// <summary>选择停下来一小会儿再显示，免得拖选、Shift+方向键时闪个不停。</summary>
    void ScheduleToolbar()
    {
        if (_toolbarTimer is null)
        {
            _toolbarTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _toolbarTimer.Tick += (_, _) =>
            {
                _toolbarTimer.Stop();
                ShowToolbar();
            };
        }
        _toolbarTimer.Stop();
        _toolbarTimer.Start();
    }

    void ShowToolbar()
    {
        if (IsReadOnly || Selection.IsEmpty || !IsKeyboardFocusWithin || Mouse.LeftButton == MouseButtonState.Pressed || RefPopupOpen) return;
        _toolbar ??= BuildToolbar();
        var rect = Selection.Start.GetCharacterRect(LogicalDirection.Forward);
        if (rect.IsEmpty) return;
        _toolbar.PlacementRectangle = new Rect(rect.Left, rect.Top, 1, rect.Height);
        _toolbar.IsOpen = false;
        _toolbar.IsOpen = true;
    }

    void HideToolbar()
    {
        _toolbarTimer?.Stop();
        if (_toolbar is not null) _toolbar.IsOpen = false;
    }

    Popup BuildToolbar()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var border = new Border
        {
            Child = panel, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(3), Margin = new Thickness(6),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.18 },
        };
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "ControlLineBrush");

        Button Make(object content, string tip, Action action, Action<TextBlock>? style = null)
        {
            var text = content as TextBlock;
            if (text is null)
            {
                text = new TextBlock { Text = (string)content, FontSize = 14 };
                text.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
            }
            style?.Invoke(text);
            var button = new Button
            {
                Content = text, ToolTip = tip, Focusable = false, Width = 30, Height = 30, Padding = new Thickness(0),
            };
            button.SetResourceReference(StyleProperty, "IconButton");
            button.Click += (_, _) =>
            {
                action();
                Dispatcher.BeginInvoke(ShowToolbar, DispatcherPriority.Background);
            };
            panel.Children.Add(button);
            return button;
        }

        Make("B", "加粗（Ctrl+B）", ToggleBold, t => t.FontWeight = FontWeights.Bold);
        Make("I", "斜体（Ctrl+I）", ToggleItalic, t => { t.FontStyle = FontStyles.Italic; t.FontFamily = new FontFamily("Georgia"); });
        Make("S", "删除线（Ctrl+Shift+X）", ToggleStrike, t => t.TextDecorations = TextDecorations.Strikethrough);
        Make(Glyph(""), "划重点（Ctrl+H）", ToggleHighlight, t => t.SetResourceReference(TextBlock.ForegroundProperty, "MarkerBrush"));
        Make(Glyph(""), "代码", ToggleCode);
        Make(Glyph(""), "链接（Ctrl+K）", () =>
        {
            HideToolbar();
            EditLink();
        });
        var separator = new Border { Width = 1, Margin = new Thickness(3, 6, 3, 6) };
        separator.SetResourceReference(Border.BackgroundProperty, "LineBrush");
        panel.Children.Add(separator);
        Button? paragraph = null;
        paragraph = Make(Glyph(""), "段落：标题、引用、列表", () =>
        {
            var menu = new ContextMenu { PlacementTarget = paragraph, Placement = PlacementMode.Bottom };
            foreach (var item in ParagraphItems()) menu.Items.Add(item);
            menu.IsOpen = true;
        });

        return new Popup
        {
            Child = border, PlacementTarget = this, Placement = PlacementMode.Top, AllowsTransparency = true, StaysOpen = true,
            PopupAnimation = PopupAnimation.Fade, Focusable = false,
        };
    }

    static TextBlock Glyph(string glyph)
    {
        var text = new TextBlock { Text = glyph, FontSize = 14 };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        return text;
    }
}
