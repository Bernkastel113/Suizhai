using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Suizhai.Ui;

/// <summary>放大查看摘录里的一张图片：按窗口大小显示（双击切换实际大小），可以复制、在文件夹中显示。Esc 关闭。</summary>
internal sealed class ImageViewerWindow : Window
{
    ImageViewerWindow(string path, string title)
    {
        Title = title;
        Width = 900;
        Height = 680;
        MinWidth = 420;
        MinHeight = 320;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 14;
        SetResourceReference(BackgroundProperty, "CanvasBrush");
        SetResourceReference(ForegroundProperty, "InkBrush");

        var bitmap = ImageHelper.Load(path);
        var image = new Image { Source = bitmap, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var scroll = new ScrollViewer
        {
            Content = image, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(16),
        };
        // 双击：在"适合窗口"和"实际大小"之间切换
        image.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2) return;
            var fit = image.Stretch == Stretch.Uniform;
            image.Stretch = fit ? Stretch.None : Stretch.Uniform;
            scroll.HorizontalScrollBarVisibility = scroll.VerticalScrollBarVisibility = fit ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        };

        var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
        status.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        status.Text = bitmap is null ? "图片文件找不到了。" : $"{bitmap.PixelWidth} × {bitmap.PixelHeight}　双击切换实际大小";

        var copy = new Button { Content = "复制图片", Padding = new Thickness(14, 4, 14, 4), IsEnabled = bitmap is not null };
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetImage(bitmap!);
                status.Text = "已复制图片。";
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                status.Text = "剪贴板正被其他程序占用，请稍后再试。";
            }
        };
        var reveal = new Button { Content = "在文件夹中显示", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0) };
        reveal.Click += (_, _) =>
        {
            if (ShellLaunch.RevealFile(path) is { } err) status.Text = $"无法打开文件夹：{err}";
        };
        var close = new Button { Content = "关闭", IsCancel = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();

        var bar = new DockPanel { Margin = new Thickness(16, 0, 16, 14) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(copy);
        buttons.Children.Add(reveal);
        buttons.Children.Add(close);
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(status);

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(scroll);
        Content = root;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    public static void Show(Window owner, string path, string title) => new ImageViewerWindow(path, title) { Owner = owner }.Show();
}
