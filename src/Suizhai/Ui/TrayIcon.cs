using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Suizhai.Ui;

/// <summary>
/// 系统托盘图标（WinForms 的 NotifyIcon，WPF 没有内置托盘控件）和菜单。
/// 菜单用 WPF 自己画，和主界面同一套样式，跟着深浅色主题变。
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    readonly Forms.NotifyIcon _icon;
    readonly System.Drawing.Icon _trayIcon;
    readonly ContextMenu _menu;
    readonly MenuItem _toolbarItem;
    readonly Func<bool> _isToolbarEnabled;

    public TrayIcon(Action openLibrary, Action quickSearch, Action screenOcr, Action quickNew, Action openSettings, Action exit,
        Func<bool> isToolbarEnabled, Action<bool> setToolbarEnabled)
    {
        _isToolbarEnabled = isToolbarEnabled;
        _menu = new ContextMenu { Placement = PlacementMode.MousePoint, StaysOpen = false };
        Add("打开摘录库", "", openLibrary, bold: true);
        Add("快速搜索", "", quickSearch);
        // 等菜单完全收起后再截屏，免得把菜单截进去
        Add("截图识字", "", () =>
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(screenOcr, System.Windows.Threading.DispatcherPriority.Background));
        Add("快速新建", "", quickNew);
        _menu.Items.Add(new Separator());
        _toolbarItem = new MenuItem { Header = "划词工具条", IsCheckable = true };
        _toolbarItem.Click += (_, _) => setToolbarEnabled(_toolbarItem.IsChecked);
        _menu.Items.Add(_toolbarItem);
        Add("设置", "", openSettings);
        _menu.Items.Add(new Separator());
        Add("退出", "", exit);

        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))!.Stream;
        _trayIcon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
        _icon = new Forms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "随摘",
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) openLibrary();
        };
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Right) ShowMenu();
        };
    }

    void Add(string header, string glyph, Action action, bool bold = false)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        icon.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var item = new MenuItem { Header = header, Icon = icon };
        if (bold) item.FontWeight = FontWeights.SemiBold;
        item.Click += (_, _) => action();
        _menu.Items.Add(item);
    }

    void ShowMenu()
    {
        _toolbarItem.IsChecked = _isToolbarEnabled();
        _menu.SetResourceReference(Control.FontFamilyProperty, "UiFont");
        _menu.IsOpen = true;
        // 菜单所在的弹出窗口要成为前台窗口，点别处时菜单才会自动收起
        if (PresentationSource.FromVisual(_menu) is HwndSource source) Native.NativeMethods.SetForegroundWindow(source.Handle);
    }

    public void ShowTip(string title, string text) => _icon.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.Info);

    public void Dispose()
    {
        _menu.IsOpen = false;
        _icon.Visible = false;
        _icon.Dispose();
        _trayIcon.Dispose();
    }
}
