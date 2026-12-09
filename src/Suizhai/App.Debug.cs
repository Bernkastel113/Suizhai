#if DEBUG
using System.Windows;
using System.Windows.Threading;
using Suizhai.Capture;
using Suizhai.Core;
using Suizhai.Ui;

namespace Suizhai;

/// <summary>
/// 调试版专用的命令行参数：截图检查界面、放示例数据、直接打开某个窗口。正式版不编译这部分。
/// 常配合 --preview（不注册快捷键、不跑后台任务）和 --data（用单独的数据目录）一起用。
/// </summary>
public partial class App
{
    /// <summary>处理调试参数。返回 true 表示已经打开了要检查的窗口，不再打开摘录库。</summary>
    bool HandleDebugArgs(string[] args)
    {
        var capture = _capture!;

        // 调试：换配色：--debug-theme light|dark，或一个松散的 XAML 配色文件（检查界面里是否还有写死的颜色）
        var theme = Array.IndexOf(args, "--debug-theme");
        if (theme >= 0 && theme + 1 < args.Length)
        {
            var value = args[theme + 1];
            if (value is "light" or "dark") ThemeService.ApplyTheme(value);
            else ThemeService.ApplyFile(Path.GetFullPath(value));
        }

        // 调试：过 2 秒把某个窗口的内容画成图片（截图检查界面，不截取真实屏幕）：--debug-render 类型名 路径
        var render = Array.IndexOf(args, "--debug-render");
        // --debug-render-after 秒数：晚一点再画（先用 UI 自动化操作一番）
        var renderAfter = Array.IndexOf(args, "--debug-render-after");
        var delay = renderAfter >= 0 && renderAfter + 1 < args.Length && int.TryParse(args[renderAfter + 1], out var seconds) ? seconds : 2;
        if (render >= 0 && render + 2 < args.Length) RenderLater(args[render + 1], args[render + 2], delay);

        // 调试用：不划词直接在鼠标处显示工具条，检查外观和"不抢焦点"
        if (args.Contains("--debug-toolbar"))
        {
            var toolbar = capture.Toolbar;
            Native.NativeMethods.GetCursorPos(out var p);
            if (args.Contains("--debug-append")) toolbar.AppendHint = _ => "调试";
            toolbar.ShowAt(p.X, p.Y, SourceWindow.FromForeground(), Task.FromResult<string?>(null), 30);
            if (args.Contains("--debug-message")) toolbar.ShowMessage("已存入收件箱", milliseconds: 30000);
            if (args.Contains("--debug-error")) toolbar.ShowMessage("原窗口已切换，请重新选择文字", error: true, milliseconds: 30000);
            return true;
        }
        // 调试：打开使用引导（--debug-step 1/2 直接看第几步）
        if (args.Contains("--debug-onboarding"))
        {
            ShowOnboarding(args.Contains("--debug-conflict") ? ["快速保存：Ctrl+Alt+S"] : null);
            var step = Array.IndexOf(args, "--debug-step");
            if (step >= 0 && step + 1 < args.Length) _onboarding!.DebugStep(int.Parse(args[step + 1]));
            return true;
        }
        // 调试：识别一张图片文件，结果显示在确认窗口里（不截屏）
        var ocrFile = Array.IndexOf(args, "--debug-ocr-file");
        if (ocrFile >= 0 && ocrFile + 1 < args.Length)
        {
            var path = args[ocrFile + 1];
            Dispatcher.BeginInvoke(async () =>
            {
                var image = new System.Windows.Media.Imaging.BitmapImage(new Uri(Path.GetFullPath(path)));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var ocr = await Ocr.OcrService.RecognizeAsync(image);
                File.WriteAllText(path + ".txt", $"lang={ocr.Language} ms={sw.ElapsedMilliseconds} error={ocr.Error}\n{ocr.Text}");
                capture.QuickWindow.ShowFor(new CaptureResult
                {
                    Status = CaptureStatus.Success, Method = "ocr", Text = ocr.Text, Note = "这是截图识字的结果，可能有个别错字，请核对后再保存。", Image = image,
                    Source = new SourceWindow { AppName = "Adobe Acrobat", ProcessName = "Acrobat", Title = "扫描件.pdf", Hwnd = new IntPtr(1) },
                });
            });
            return true;
        }
        // 调试：用一张图片代替屏幕画面，在一块小区域里显示框选层（不截取真实屏幕）
        var snipDemo = Array.IndexOf(args, "--debug-snip-demo");
        if (snipDemo >= 0 && snipDemo + 1 < args.Length)
        {
            var image = new System.Windows.Media.Imaging.BitmapImage(new Uri(Path.GetFullPath(args[snipDemo + 1])));
            Native.NativeMethods.GetCursorPos(out var c);
            var bounds = new Native.NativeMethods.RECT { Left = c.X, Top = c.Y, Right = c.X + image.PixelWidth, Bottom = c.Y + image.PixelHeight };
            var window = new Ocr.ScreenSnipWindow(image, bounds) { Topmost = false, ShowActivated = false };
            window.Show();
            if (args.Contains("--with-selection"))
                Dispatcher.BeginInvoke(() => window.DebugShowSelection(new Rect(window.ActualWidth * 0.08, window.ActualHeight * 0.3,
                    window.ActualWidth * 0.62, window.ActualHeight * 0.35)), DispatcherPriority.Loaded);
            return true;
        }
        if (args.Contains("--debug-search"))
        {
            Dispatcher.BeginInvoke(ToggleSearch);
            // --debug-preview 搜索词 选中字数：打开全文预览
            var pv = Array.IndexOf(args, "--debug-preview");
            if (pv >= 0 && pv + 2 < args.Length)
            {
                var (pq, ps) = (args[pv + 1], int.Parse(args[pv + 2]));
                Dispatcher.BeginInvoke(() => _searchPopup?.DebugPreview(pq, ps), DispatcherPriority.Loaded);
            }
            return true;
        }
        if (args.Contains("--debug-settings"))
        {
            var tab = Array.IndexOf(args, "--debug-tab");
            var tabIndex = tab >= 0 && tab + 1 < args.Length ? int.Parse(args[tab + 1]) : 0;
            Dispatcher.BeginInvoke(() => ShowSettings(tabIndex));
            return true;
        }
        // 调试：空数据库里放几条示例摘录（两个网页来源、一个文档来源），检查"来源"和导出
        if (args.Contains("--debug-seed") && Services.Categories.TotalCount() == 0) SeedSamples();
        if (args.Contains("--debug-quick-ocr"))
        {
            capture.QuickWindow.ShowFor(new CaptureResult
            {
                Status = CaptureStatus.Success, Method = "ocr", Note = "这是截图识字的结果，可能有个别错字，请核对后再保存。",
                Text = "随摘是一个本地运行的摘录工具，在任何软件里选中文\n字，按快捷键，确认后保存到分类里，之后可以随时搜\n索、查看和导出。\n使用 Windows 自带的离线文字识别，不联网，图片不会\n离开你的电脑。",
                Source = new SourceWindow { AppName = "Adobe Acrobat", ProcessName = "Acrobat", Title = "扫描件.pdf", Hwnd = new IntPtr(1) },
            });
            return true;
        }
        if (args.Contains("--debug-quick"))
        {
            capture.QuickWindow.ShowFor(new CaptureResult
            {
                Status = CaptureStatus.Success,
                Method = "clipboard",
                Text = "缓存击穿是指一个热点 key 在过期的瞬间，大量并发请求直接打到数据库。\n常见做法：互斥锁重建缓存，或者逻辑过期 + 异步刷新。",
                Url = "https://example.com/redis-cache",
                Source = new SourceWindow { AppName = "Microsoft Edge", ProcessName = "msedge", Title = "Redis 缓存三大问题详解 - 技术博客" },
            });
            return true;
        }
        // 调试：--preview 下也立即跑一次笔记同步和自动备份（含第二位置），检查结果文件
        if (args.Contains("--debug-sync"))
        {
            _ = NotesSync?.RunAsync();
            _ = Backups.RunAsync();
        }
        // 调试：打开摘录库后选中第几个来源 / 第几条摘录，方便截图检查
        var debugSelect = Array.IndexOf(args, "--debug-select");
        if (debugSelect >= 0 && debugSelect + 2 < args.Length)
        {
            ShowLibrary();
            var (si, ei) = (int.Parse(args[debugSelect + 1]), int.Parse(args[debugSelect + 2]));
            var q = Array.IndexOf(args, "--debug-query");
            var query = q >= 0 && q + 1 < args.Length ? args[q + 1] : null;
            Dispatcher.BeginInvoke(() => _libraryWindow!.DebugSelect(si, ei, query), DispatcherPriority.Loaded);
            // --debug-collapsed：侧栏收起；--debug-focus：专注阅读；--debug-compact：紧凑列表
            if (args.Contains("--debug-compact"))
            {
                Services.Settings.ListDensity = "compact";
                ThemeService.ApplyReading(Services.Settings);
            }
            var palette = Array.IndexOf(args, "--debug-palette");
            if (palette >= 0 && palette + 1 < args.Length)
                After(TimeSpan.FromSeconds(1), () => _libraryWindow!.DebugPalette(args[palette + 1] == "-" ? "" : args[palette + 1]));
            Dispatcher.BeginInvoke(() => _libraryWindow!.DebugLayout(args.Contains("--debug-collapsed"), args.Contains("--debug-focus"),
                    args.Contains("--debug-sources")),
                DispatcherPriority.Loaded);
            if (args.Contains("--debug-picker")) After(TimeSpan.FromSeconds(1), () => _libraryWindow!.DebugOpenPicker());
            // --debug-review：打开回顾卡片（--debug-reveal 翻到正文）；--debug-edit：正文切到源码
            if (args.Contains("--debug-review")) After(TimeSpan.FromSeconds(1), () => _libraryWindow!.DebugReview(args.Contains("--debug-reveal")));
            if (args.Contains("--debug-edit")) After(TimeSpan.FromSeconds(1), () => _libraryWindow!.DebugEdit());
            var go = Array.IndexOf(args, "--debug-next");
            if (go >= 0 && go + 1 < args.Length)
            {
                var n = int.Parse(args[go + 1]);
                After(TimeSpan.FromSeconds(1), () => _libraryWindow!.DebugNextMatch(n));
            }
            return true;
        }
        return false;
    }

    void After(TimeSpan delay, Action action)
    {
        var timer = new DispatcherTimer { Interval = delay };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
    }

    /// <summary>过几秒（默认 2 秒）把指定类型的窗口画成 PNG。</summary>
    void RenderLater(string typeName, string file, int seconds = 2) => After(TimeSpan.FromSeconds(seconds), () =>
    {
        // 快速搜索失去焦点会自己收起，所以隐藏了的窗口也照样画
        var w = Windows.Cast<Window>().LastOrDefault(x => x.GetType().Name == typeName);
        // 画窗口模板的根（包含装饰层，正文里的命中高亮在装饰层上）
        if (w is null || System.Windows.Media.VisualTreeHelper.GetChildrenCount(w) == 0
            || System.Windows.Media.VisualTreeHelper.GetChild(w, 0) is not FrameworkElement root)
        {
            File.WriteAllText(file + ".err", $"window {typeName} not found");
            return;
        }
        if (!w.IsVisible) w.Show();
        root.UpdateLayout();
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(root);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(root);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var stream = File.Create(file);
        encoder.Save(stream);
    });

    void SeedSamples()
    {
        void Seed(string body, string app, string process, string title, string url, string note = "") =>
            Services.Excerpts.Add(new ExcerptDraft
            {
                Body = body, Note = note,
                Source = new ExcerptSource { App = app, Process = process, Title = title, Url = url, CaptureMethod = "clipboard" },
            });
        Seed("缓存击穿是指一个热点 key 在过期的瞬间，大量并发请求直接打到数据库。", "Microsoft Edge", "msedge",
            "Redis 缓存三大问题详解 - 个人 - Microsoft​ Edge", "https://example.com/redis-cache");
        Seed("常见做法：互斥锁重建缓存，或者逻辑过期 + 异步刷新。", "Microsoft Edge", "msedge",
            "Redis 缓存三大问题详解 - 个人 - Microsoft​ Edge", "https://example.com/redis-cache#solution", "面试常问");
        Seed("缓存雪崩：大量 key 同时过期。给过期时间加随机值。", "Microsoft Edge", "msedge",
            "Redis 缓存三大问题详解 - 个人 - Microsoft​ Edge", "https://example.com/redis-cache");
        Seed("写作时先写骨架，再填血肉。", "Google Chrome", "chrome", "写作的方法 - Google Chrome", "https://example.org/writing");
        Seed("每天写一点，比偶尔写很多更有用。", "Google Chrome", "chrome", "写作的方法 - Google Chrome", "https://example.org/writing");
        Seed("扫描件第一段。", "Adobe Acrobat", "Acrobat", "论文.pdf - Adobe Acrobat Reader (64-bit)", "");
        Seed("扫描件第二段。", "Adobe Acrobat", "Acrobat", "论文.pdf - Adobe Acrobat Reader (64-bit)", "");
        Seed("一条单独的摘录。", "记事本", "notepad", "随手记.txt - 记事本", "");
        // 同一份论文换了个阅读器打开：被分成了两个来源，用来试"合并"
        Seed("扫描件第三段。", "福昕阅读器", "FoxitPDFReader", "论文.pdf - 福昕阅读器", "");
        Seed(string.Join("\n\n", Enumerable.Range(1, 14).Select(i =>
                $"第 {i} 段：缓存要设置合理的过期时间，" + (i % 5 == 0 ? "热点数据可以用互斥锁防止击穿，" : "") + "并且监控命中率。")),
            "Microsoft Edge", "msedge", "长文：缓存实践 - Microsoft Edge", "https://example.com/long");
        Services.Excerpts.SetStarredMany(Services.Excerpts.Query(new ExcerptFilter { Search = "击穿" }).Select(x => x.Id).ToList(), true);

        // 2.0：分类和子分类、标签、智能视图
        var tech = Services.Categories.Create("技术");
        Services.Categories.Create("数据库", tech);
        var read = Services.Categories.Create("读书");
        var novel = Services.Categories.Create("小说", read);
        Services.Excerpts.MoveMany(Services.Excerpts.Query(new ExcerptFilter { Search = "缓存" }).Select(x => x.Id).ToList(), tech);
        Services.Excerpts.MoveMany(Services.Excerpts.Query(new ExcerptFilter { Search = "写作" }).Select(x => x.Id).ToList(), read);
        Services.Excerpts.MoveMany(Services.Excerpts.Query(new ExcerptFilter { Search = "扫描件" }).Select(x => x.Id).ToList(), novel);
        Services.Excerpts.AddTagsMany(Services.Excerpts.Query(new ExcerptFilter { Search = "缓存" }).Select(x => x.Id).ToList(), ["redis", "面试"]);
        Services.Excerpts.AddTagsMany(Services.Excerpts.Query(new ExcerptFilter { Search = "写" }).Select(x => x.Id).ToList(), ["写作"]);
        Services.SavedViews.Create("本月技术", "in:技术 after:本月");

        // 2.0 M3：格式与划重点、颜色标签、回顾
        var formatted = Services.Excerpts.Add(new ExcerptDraft
        {
            Body = "## 缓存的三个问题\n\n面试时要能**一句话说清楚**，*别背定义*，~~也别只说名字~~：\n\n- 穿透：查询==根本不存在==的数据\n- 击穿：一个热点 key 过期\n- 雪崩：大量 key 同时过期\n\n> 先保证正确，再追求性能。\n\n参考 `SETNX` 实现互斥锁，详见 https://example.com/redis-lock 。",
            Note = "复习时先想三个名字，再想各自的解决办法。", CategoryId = tech, Tags = ["redis", "面试"],
            Source = new ExcerptSource { App = "Microsoft Edge", Process = "msedge", Title = "Redis 缓存三大问题详解 - Microsoft Edge", Url = "https://example.com/redis-cache", CaptureMethod = "clipboard" },
        });
        var all = Services.Excerpts.Query(new ExcerptFilter()).Select(x => x.Id).ToList();
        Services.Excerpts.SetColorMany(all.Take(2).ToList(), 1);
        Services.Excerpts.SetColorMany(all.Skip(3).Take(2).ToList(), 4);
        Services.Excerpts.SetColorMany(all.Skip(6).Take(1).ToList(), 5);
        Services.Reviews.Add([formatted, .. all.Skip(4).Take(2)], DateTime.Today);

        // 2.0 M3 第二批：截图摘录（画一张小柱状图当截图）、关联与引用
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, 360, 200));
            var bars = new[] { 60, 120, 90, 160, 110 };
            for (var i = 0; i < bars.Length; i++)
                dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2F, 0x6F, 0x5E)), null,
                    new Rect(30 + i * 64, 180 - bars[i], 40, bars[i]));
        }
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(360, 200, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var chart = Services.Excerpts.Add(new ExcerptDraft
        {
            Body = "命中率随过期策略的变化（截图）", CategoryId = tech, Tags = ["redis"],
            Attachments = [ImageHelper.Save(Services.Attachments, bitmap)],
            Source = new ExcerptSource { App = "Microsoft Edge", Process = "msedge", Title = "Redis 缓存三大问题详解 - Microsoft Edge", Url = "https://example.com/redis-cache", CaptureMethod = "ocr" },
        });
        Services.Links.Link(formatted, chart);
        Services.Excerpts.Update(formatted, Services.Excerpts.Get(formatted)!.Body + $"\n\n数据见 [[#{chart}]]。", Services.Excerpts.Get(formatted)!.Note,
            tech, ["redis", "面试"], "https://example.com/redis-cache");
    }
}
#endif
