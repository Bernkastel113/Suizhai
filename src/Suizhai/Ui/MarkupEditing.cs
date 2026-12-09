using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Suizhai.Core.Markup;

namespace Suizhai.Ui;

/// <summary>
/// 正文输入框里的格式快捷键：Ctrl+B 加粗（**…**），Ctrl+H 划重点（==…==），再按一次去掉。
/// 只替换改动的那一段，输入框自己的撤销（Ctrl+Z）照样能用。
/// </summary>
public static class MarkupEditing
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(MarkupEditing), new PropertyMetadata(false, OnChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;
        box.PreviewKeyDown -= OnKeyDown;
        if (e.NewValue is true) box.PreviewKeyDown += OnKeyDown;
    }

    static void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { IsReadOnly: false } box || Keyboard.Modifiers != ModifierKeys.Control) return;
        var marker = e.Key switch { Key.B => "**", Key.H => "==", _ => null };
        if (marker is null) return;
        Toggle(box, marker);
        // 不再交给窗口：摘录库里 Ctrl+B 平时是收起侧栏
        e.Handled = true;
    }

    /// <summary>给选中的文字加上或去掉标记（右键菜单也用这个）。</summary>
    public static void Toggle(TextBox box, string marker)
    {
        var old = box.Text;
        var (text, selStart, selLength) = LiteMarkdown.ToggleWrap(old, box.SelectionStart, box.SelectionLength, marker);
        if (text == old) return;
        // 只替换前后不同的那一段
        var prefix = 0;
        while (prefix < old.Length && prefix < text.Length && old[prefix] == text[prefix]) prefix++;
        var suffix = 0;
        while (suffix < old.Length - prefix && suffix < text.Length - prefix && old[^(suffix + 1)] == text[^(suffix + 1)]) suffix++;
        box.Select(prefix, old.Length - prefix - suffix);
        box.SelectedText = text.Substring(prefix, text.Length - prefix - suffix);
        box.Select(selStart, selLength);
    }
}
