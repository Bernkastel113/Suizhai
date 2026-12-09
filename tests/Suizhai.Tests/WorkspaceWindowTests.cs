using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Suizhai.Core;
using Suizhai.Core.Settings;
using Suizhai.Library;
using Suizhai.Startup;
using Suizhai.Ui;

namespace Suizhai.Tests;

sealed class InteractiveUiFactAttribute : FactAttribute
{
    public InteractiveUiFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SUIZHAI_UI_TESTS") != "1" &&
            Environment.GetEnvironmentVariable("SUIZHAI_WORKSPACE_EVIDENCE") is null)
        {
            Skip = "交互窗口冒烟测试会弹出真实桌面窗口，默认跳过；需设置 SUIZHAI_UI_TESTS=1 运行。";
        }
    }
}

[Collection("WpfApp")]
public class WorkspaceWindowTests
{
    sealed class PreviewApp : App
    {
        protected override void OnStartup(StartupEventArgs e) { }
    }

#if DEBUG
    [Fact]
    public void PreviewInstancesAreScopedToTheirDataDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "suizhai-preview", Guid.NewGuid().ToString("N"));
        using var first = SingleInstance.TryAcquirePreview(directory);
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryAcquirePreview(directory + Path.DirectorySeparatorChar));
        using var other = SingleInstance.TryAcquirePreview(directory + "-other");
        Assert.NotNull(other);
    }
#endif

    [InteractiveUiFact]
    [Trait("Category", "InteractiveUI")]
    public void NarrowReadingAndAddingToMaterialsPreserveSearchAndSelection()
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { VerifyWorkspace(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Workspace smoke test timed out.");
        failure?.Throw();
    }

    static void VerifyWorkspace()
    {
        using var fixture = new LibraryFixture();
        var services = fixture.Services;
        services.Settings.Theme = "light";
        services.Settings.MarkupRulesVersion = 2;
        var id = services.Excerpts.Add(new ExcerptDraft
        {
            Body = "An index is an ordered view of the collection. Its usefulness depends on how easily readers can find the source.",
            Translation = "索引按一定顺序组织资料。它是否好用，取决于读者能否方便地回到出处。",
            Note = "写项目文档时，把检索词和原始出处一起留下。",
            Source = new ExcerptSource
            {
                Title = "给资料建索引", App = "Microsoft Edge", Process = "msedge", Url = "https://example.org/index"
            }
        });
        var other = fixture.Add("A collection can grow faster than its taxonomy.", tags: "归档", title: "设计笔记");
        fixture.Add("Keep the collection easy to browse as it grows.", tags: "归档", title: "素材管理");
        fixture.Add("Revisit where the collection came from before sharing an isolated quote.", tags: "写作", title: "引用原文");
        fixture.Add("Group notes by the questions they answer. Keep a link back to the collection.", tags: "检索", title: "研究方法");
        var longExcerpt = fixture.Add(string.Join("\n\n",
            Enumerable.Range(1, 160).Select(n => $"第 {n} 段。为摘录标记必要的出处，保留方便检索的词语和相关的上下文。"))
            + "\n\n末尾包含远处命中。", title: "长文阅读测试");
        services.Reviews.Add([id, other, longExcerpt], DateTime.Today);
        var app = new PreviewApp { ThemeMode = ThemeMode.Light, ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var dictionary in new[] { "Light", "Controls" })
        {
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/Suizhai;component/Themes/{dictionary}.xaml")
            });
        }
        ThemeService.ApplyAppearance(services.Settings);
        try
        {
            var window = new LibraryWindow(services) { Width = 1280, Height = 790, ShowActivated = false };
            window.Show();
            Click(window.OverviewTab);
            Drain();
            Snapshot(window, "改版-概览浅色");
            ThemeService.ApplyTheme("dark");
            Drain();
            Snapshot(window, "改版-概览深色");
            ThemeService.ApplyTheme("light");
            window.ShowExcerpt(id, "collection");
            Drain();
            Snapshot(window, "改版-摘录库");

            var vm = (LibraryViewModel)window.DataContext;
            Assert.Equal(id, vm.Detail.CurrentId);
            Assert.Equal("collection", vm.SearchText);
            Assert.True(vm.IsSidebarCollapsed);
            Assert.Equal(1, window.DetailView.RichBody.MatchCount);
            Click(window.DetailView.TranslationJump);
            Drain();
            Assert.Equal("active", window.DetailView.TranslationJump.Tag);
            Assert.True(window.DetailView.TranslationBox.IsVisible);
            Assert.Equal("双栏对照", window.DetailView.TranslationJump.Content?.ToString());
            Snapshot(window, "改版-双栏对照");
            vm.ToggleSidebarCommand.Execute(null);
            Drain();
            Assert.Equal(Visibility.Collapsed, window.DetailView.SplitToggleLink.Visibility);
            Assert.Equal("译文", window.DetailView.TranslationJump.Content?.ToString());
            Snapshot(window, "改版-抽屉展开");
            vm.ToggleSidebarCommand.Execute(null);
            Drain();
            Assert.Equal("双栏对照", window.DetailView.TranslationJump.Content?.ToString());
            Click(window.DetailView.BodyJump);
            Drain();
            window.DetailView.NoteBox.Text = "记录检索词和原始出处。";
            vm.SaveDetailCommand.Execute(null);
            Assert.Equal("记录检索词和原始出处。", services.Excerpts.Get(id)?.Note);
            window.Width = 960;
            window.Height = 600;
            ThemeService.ApplyTheme("dark");
            Drain();
            Assert.True(window.CompactBack.IsVisible);
            var body = window.DetailView.RichBody;
            Assert.Contains(body.Highlighter, AdornerLayer.GetAdornerLayer(body).GetAdorners(body));
            Snapshot(window, "改版-窄窗深色");
            Click(window.CompactBack);
            Assert.True(window.ListPane.IsVisible);
            Assert.False(window.DetailArea.IsVisible);
            Assert.Equal(id, Assert.Single(vm.SelectedIds));
            Assert.Equal("collection", window.SearchBox.Text);

            window.ShowExcerpt(id, "collection");
            Drain();
            void UseMaterialPicker(Action<MaterialPickerWindow> interact)
            {
                var pending = window.Dispatcher.InvokeAsync(() =>
                {
                    var picker = Assert.Single(app.Windows.OfType<MaterialPickerWindow>());
                    try { interact(picker); }
                    finally { if (picker.IsVisible) picker.Close(); }
                }, DispatcherPriority.Background);
                vm.Detail.AddToMaterialListCommand.Execute(null);
                Drain();
                pending.Task.GetAwaiter().GetResult();
            }

            UseMaterialPicker(picker =>
            {
                Snapshot(picker, "改版-首次加入清单");
                picker.NewNameBox.Text = " ";
                Click(picker.CreateButton);
                Assert.True(picker.IsVisible);
                Assert.Contains("清单名称", picker.ErrorText.Text);
                Assert.Equal(" ", picker.NewNameBox.Text);
                picker.NewNameBox.Text = "资料索引";
                Click(picker.CreateButton);
            });
            var list = Assert.Single(services.MaterialLists.List());
            Assert.Equal(id, Assert.Single(services.MaterialLists.Entries(list.Id)).ExcerptId);
            Assert.Contains("资料索引", vm.ToastText);
            Assert.Equal("collection", vm.SearchText);
            Assert.Equal(id, vm.Detail.CurrentId);

            window.ShowExcerpt(other, "collection");
            Drain();
            Assert.False(window.DetailView.NoteFrame.IsVisible);
            Click(window.DetailView.NoteJump);
            Drain();
            Assert.True(window.DetailView.NoteFrame.IsVisible);
            Assert.Equal("active", window.DetailView.NoteJump.Tag);
            UseMaterialPicker(picker =>
            {
                Assert.Equal(list, picker.ListsBox.SelectedItem);
                Click(picker.AddButton);
            });
            Assert.Equal([id, other], services.MaterialLists.Entries(list.Id).Select(row => row.ExcerptId).ToArray());
            Assert.Equal(other, vm.Detail.CurrentId);
            Assert.Equal("collection", vm.SearchText);

            ThemeService.ApplyTheme("light");
            window.Width = 1200;
            window.Height = 760;
            Click(window.MaterialsTab);
            Drain();
            var materials = Assert.IsType<MaterialListsView>(window.MaterialsArea.Content);
            Assert.Equal(list.Name, materials.ListTitle.Text);
            Assert.Equal(2, materials.EntriesBox.Items.Count);
            Snapshot(window, "改版-素材清单");
            Click(materials.OpenButton);
            Assert.False(window.MaterialsArea.IsVisible);
            Assert.Equal(id, vm.Detail.CurrentId);
            Assert.Equal("collection", vm.SearchText);

            var entry = services.Excerpts.Get(id)!;
            var translation = new TranslationWindow(new TranslationSettings { Endpoint = "http://127.0.0.1:8000" },
                entry.Body, _ => null) { Owner = window, ShowActivated = false };
            translation.TranslatedBox.Text = entry.Translation;
            translation.Show();
            Drain();
            Assert.True(translation.CopyButton.IsEnabled);
            Assert.True(translation.SaveBilingualButton.IsEnabled);
            Assert.Equal(1, Grid.GetColumn(translation.TranslatedPane));
            Snapshot(translation, "改版-翻译双栏");
            translation.Width = 520;
            Drain();
            Assert.Equal(1, Grid.GetRow(translation.TranslatedPane));
            Assert.Equal(0, Grid.GetColumn(translation.TranslatedPane));
            translation.Close();

            var capture = new QuickCaptureWindow(services) { Owner = window, ShowActivated = false };
            capture.ShowFor(new Suizhai.Capture.CaptureResult
            {
                Text = "缓存击穿是指热点 key 在过期瞬间遭遇大量并发请求直击数据库；常见做法是互斥锁重建或逻辑过期 + 异步刷新。",
                Url = "https://example.org/redis-cache",
                Source = new Suizhai.Capture.SourceWindow { AppName = "Microsoft Edge", ProcessName = "msedge", Title = "Redis 缓存三大问题详解" },
            });
            Drain();
            Snapshot(capture, "改版-快速保存");
            capture.Close();

            var settingsWin = new SettingsWindow(services) { Owner = window, ShowActivated = false };
            settingsWin.Show();
            settingsWin.ShowPage(SettingsPage.Appearance);
            Drain();
            Snapshot(settingsWin, "改版-设置外观");
            settingsWin.ShowPage(SettingsPage.General);
            Drain();
            Snapshot(settingsWin, "改版-设置常规");
            settingsWin.Close();

            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.ShowExcerpt(longExcerpt, "远处命中");
            Drain();
            Assert.True(window.CompactBack.IsVisible);
            Assert.Equal(1, window.DetailView.RichBody.MatchCount);
            Assert.True(window.DetailView.GoMatch(1));
            Drain();
            Assert.True(window.DetailView.RichBody.VerticalOffset > 0);
            Assert.True(window.DetailView.ReadingProgress.IsVisible);
            window.DetailView.ReadingProgress.Value = 0.5;
            Drain();
            var range = window.DetailView.RichBody.ExtentHeight - window.DetailView.RichBody.ViewportHeight;
            Assert.InRange(window.DetailView.RichBody.VerticalOffset / range, 0.47, 0.53);
            Snapshot(window, "改版-长文进度");
            Click(window.DetailView.BodyJump);
            Drain();
            Assert.Equal(0, window.DetailView.RichBody.VerticalOffset);
        }
        finally { app.ExitApp(); }
    }

    static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));

    static void Drain() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    static void Snapshot(Window window, string name)
    {
        var directory = Environment.GetEnvironmentVariable("SUIZHAI_WORKSPACE_EVIDENCE");
        if (directory is null) return;
        if (window is LibraryWindow library)
        {
            if (library.DetailView.IsVisible) WaitForFade(library, library.DetailView);
            if (library.OverviewView.IsVisible) WaitForFade(library, library.OverviewView);
            if (library.Sidebar.IsVisible) WaitForFade(library, library.Sidebar);
        }
        window.UpdateLayout();
        var visual = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        var dpi = VisualTreeHelper.GetDpi(visual);
        var bitmap = new RenderTargetBitmap((int)Math.Round(visual.ActualWidth * dpi.DpiScaleX),
            (int)Math.Round(visual.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(directory, name + ".png"));
        encoder.Save(output);
    }

    static void WaitForFade(LibraryWindow window, UIElement target)
    {
        var frame = new DispatcherFrame();
        var expires = DateTime.UtcNow.AddSeconds(2);
        var timer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        timer.Tick += (_, _) => frame.Continue = target.Opacity < 1 && DateTime.UtcNow < expires;
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Assert.Equal(1d, target.Opacity);
    }
}
