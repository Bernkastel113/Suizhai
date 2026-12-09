using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Input;
using Suizhai.Library;

namespace Suizhai.Ui;

/// <summary>回顾模式的卡片。正文用阅读视图排版；键盘：空格翻面，1 再看看，2（或回车）记住了，3 不再回顾，Ctrl+Z 撤回，Esc 结束。</summary>
public partial class ReviewSessionView : UserControl
{
    ReviewSessionViewModel? _vm;

    public ReviewSessionView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
            _vm = DataContext as ReviewSessionViewModel;
            if (_vm is not null) _vm.PropertyChanged += OnVmChanged;
        };
    }

    void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReviewSessionViewModel.Body) && _vm is { } vm)
        {
            BodyView.Document = MarkupRenderer.Render(vm.Body, "", url => _ = ShellLaunch.OpenUrl(url)).Document;
        }
    }

    /// <summary>回顾打开时窗口把按键交给这里。返回是否处理了。</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        if (_vm is not { IsOpen: true } vm) return false;
        var mods = Keyboard.Modifiers;
        // 焦点已停留在某个按钮上时，把 Space / Enter 交还按钮自身触发，避免误把"在摘录库里打开"当成"记住了"
        if (mods == ModifierKeys.None && e.Key is Key.Space or Key.Enter && Keyboard.FocusedElement is Button)
            return false;
        if (e.Key == Key.Z && mods == ModifierKeys.Control) vm.UndoCommand.Execute(null);
        else if (mods != ModifierKeys.None) return false;
        else if (e.Key == Key.Escape) vm.CloseCommand.Execute(null);
        else if (e.Key == Key.Space) vm.RevealCommand.Execute(null);
        else if (e.Key is Key.D1 or Key.NumPad1) vm.AgainCommand.Execute(null);
        else if (e.Key is Key.D2 or Key.NumPad2 or Key.Enter)
        {
            if (vm.Finished && e.Key == Key.Enter) vm.CloseCommand.Execute(null);
            else vm.RememberCommand.Execute(null);
        }
        else if (e.Key is Key.D3 or Key.NumPad3)
        {
            // 未翻面时按 3 先翻面，防止尚未看正文就误把摘录移出回顾
            if (!vm.Revealed) vm.RevealCommand.Execute(null);
            else vm.StopCommand.Execute(null);
        }
        else return false;
        return true;
    }
}
