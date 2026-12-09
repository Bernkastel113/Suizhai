using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using Suizhai.Core;
using Suizhai.Library;

namespace Suizhai.Ui;

/// <summary>WPF 桌面端的 <see cref="ILibraryUi"/> 实现：承载弹窗、文件夹选择、剪贴板、外部链接与设置窗口调用。</summary>
internal sealed class WpfLibraryUi(Window owner, AppServices services) : ILibraryUi
{
    static MessageBoxImage ToImage(DialogIcon icon) => icon switch
    {
        DialogIcon.Information => MessageBoxImage.Information,
        DialogIcon.Question => MessageBoxImage.Question,
        DialogIcon.Warning => MessageBoxImage.Warning,
        DialogIcon.Error => MessageBoxImage.Error,
        _ => MessageBoxImage.None,
    };

    public bool AskDiscardUnsaved(string reason)
    {
        if (!owner.IsVisible) owner.Show();
        return MessageBox.Show(owner, $"当前摘录的修改没能保存：{reason}\n\n放弃这些修改吗？选“否”留下来接着改。", "随摘",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    public bool Confirm(string title, string message, DialogIcon icon, bool defaultOk) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.OKCancel, ToImage(icon),
            defaultOk ? MessageBoxResult.OK : MessageBoxResult.Cancel) == MessageBoxResult.OK;

    public bool AskYesNo(string title, string message, DialogIcon icon) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, ToImage(icon)) == MessageBoxResult.Yes;

    public void Inform(string title, string message, DialogIcon icon) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.OK, ToImage(icon));

    public string? AskText(string title, string label, string initial, bool allowEmpty) =>
        TextPromptWindow.Ask(owner, title, label, initial, allowEmpty);

    public SourceGroup? PickSource(SourceGroup from, IReadOnlyList<SourceGroup> all) =>
        SourcePickerWindow.Pick(owner, from, all);

    public string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    public void RevealInExplorer(string path) => ShellLaunch.RevealFile(path);

    public bool SetClipboard(string text)
    {
        try
        {
            Clipboard.SetDataObject(text, true);
            return true;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    public string? OpenUrl(Uri uri) => OpenWebAddress(uri.AbsoluteUri);

    // Uri.AbsoluteUri 会把 text 指令内的 %2D 还原成带有语法含义的连字符。
    public string? OpenTextFragment(Uri uri) => OpenWebAddress(uri.OriginalString);

    static string? OpenWebAddress(string address) => ShellLaunch.OpenUrl(address);

    public void OpenSettings(SettingsPage? page) => App.Current.ShowSettings(page);

    public void SetTheme(string theme)
    {
        services.Settings.Theme = theme;
        ThemeService.ApplyTheme(theme);
        App.Current.TrySaveSettings();
        services.NotifySettingsChanged();
    }

    public void SaveSettings() => App.Current.TrySaveSettings();

    public long? PickExcerpt(string title, long? exclude) => ExcerptPickerWindow.Pick(owner, services, title, exclude);

    public void ShowImage(string path, string title) => ImageViewerWindow.Show(owner, path, title);

    public IReadOnlyList<long>? Import(long defaultCategory) => ImportWindow.Run(owner, services, defaultCategory);
}
