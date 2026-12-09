using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Suizhai.Ui;

/// <summary>输入一行文字的小对话框（新建、重命名分类用）。</summary>
internal sealed class TextPromptWindow : Window
{
    readonly TextBox _box;

    TextPromptWindow(string title, string label, string initial)
    {
        Title = title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 14;
        SetResourceReference(BackgroundProperty, "PageBrush");
        SetResourceReference(ForegroundProperty, "InkBrush");

        _box = new TextBox { Text = initial, Margin = new Thickness(0, 6, 0, 16) };
        var ok = new Button { Content = "确定", IsDefault = true, Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(8, 0, 0, 0), Style = (Style)Application.Current.FindResource("PrimaryButton") };
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 6, 16, 6) };
        ok.Click += (_, _) => DialogResult = true;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.FindResource("FieldLabel") });
        panel.Children.Add(_box);
        panel.Children.Add(buttons);
        Content = panel;

        Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); Keyboard.Focus(_box); };
    }

    /// <summary>取消或留空返回 null。allowEmpty 为 true 时，留空点确定返回空字符串（例如"恢复默认名称"）。</summary>
    public static string? Ask(Window owner, string title, string label, string initial = "", bool allowEmpty = false)
    {
        var dialog = new TextPromptWindow(title, label, initial) { Owner = owner, Topmost = owner.Topmost };
        if (dialog.ShowDialog() != true) return null;
        var text = dialog._box.Text.Trim();
        return text.Length > 0 || allowEmpty ? text : null;
    }
}
