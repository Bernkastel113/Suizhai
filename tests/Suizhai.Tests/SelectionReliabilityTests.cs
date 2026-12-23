using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Suizhai.Capture;
using Suizhai.Core.Diagnostics;
using Suizhai.Core.Selection;
using Suizhai.Native;
using Suizhai.Selection;
using Suizhai.Ui;

namespace Suizhai.Tests;

/// <summary>
/// 划词工具条可靠性回归测试：覆盖浮条重复显隐、全屏与窗口归属判断、光标状态切换以及 UIA 辅助进程冷启动隔离。
/// </summary>
public sealed class SelectionReliabilityTests
{
    static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/Suizhai;component/Themes/Light.xaml"),
                    });
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/Suizhai;component/Themes/Controls.xaml"),
                    });
                }
                action();
            }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    [Fact]
    public void SelectionToolbar_keeps_opaque_base_value_and_topmost_across_repeated_shows()
    {
        RunSta(() =>
        {
            var toolbar = new SelectionToolbar();
            try
            {
                toolbar.ButtonSettings = () => (["save", "copy"], true);
                var src = new SourceWindow { Hwnd = new IntPtr(1), ProcessName = "msedge", AppName = "Edge" };

                toolbar.ShowAt(-30000, -30000, src, Task.FromResult<string?>("first"), 4);
                Assert.True(toolbar.IsVisible);
                Assert.Equal(1.0, toolbar.ReadLocalValue(UIElement.OpacityProperty));
                var hwnd = new WindowInteropHelper(toolbar).Handle;
                Assert.NotEqual(0, NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64() & 0x00000008L); // WS_EX_TOPMOST

                toolbar.HideNow();
                Assert.False(toolbar.IsVisible);

                toolbar.ShowAt(-30000, -30000, src, Task.FromResult<string?>("second"), 4);
                Assert.True(toolbar.IsVisible);
                Assert.Equal(1.0, toolbar.ReadLocalValue(UIElement.OpacityProperty));
                Assert.NotEqual(0, NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64() & 0x00000008L);
            }
            finally
            {
                toolbar.HideNow();
                toolbar.Close();
            }
        });
    }

    [Fact]
    public void Drag_starting_from_pointer_margin_or_selected_text_into_text_is_recognized()
    {
        var d = new SelectionGestureDetector();
        d.MouseDown(100, 100, 0, CursorKind.Pointer);
        Assert.Equal(SelectionGesture.Drag, d.MouseUp(220, 100, 300, CursorKind.Text));
        Assert.Equal(CursorKind.Text, d.EffectiveCursor);
    }

    [Fact]
    public void IsFullscreenWindow_excludes_frameless_maximized_desktop_apps_like_chatgpt()
    {
        var monitor = new NativeMethods.RECT { Left = 0, Top = 0, Right = 2560, Bottom = 1600 };
        var fullRect = new NativeMethods.RECT { Left = 0, Top = 0, Right = 2560, Bottom = 1600 };

        // ChatGPT 等自绘标题栏 Electron 应用最大化时的真实样式：无 WS_CAPTION，但有 WS_MAXIMIZE + WS_THICKFRAME
        const long chatGptMaximizedStyle = 0x15070000;
        Assert.False(SelectionWatcher.IsFullscreenWindow("Chrome_WidgetWin_1", isZoomed: true, chatGptMaximizedStyle, fullRect, monitor));

        // 浏览器 F11 / 游戏无边框全屏：非 Zoomed 且无 WS_THICKFRAME、无 WS_CAPTION
        const long trueFullscreenStyle = 0x16000000;
        Assert.True(SelectionWatcher.IsFullscreenWindow("Chrome_WidgetWin_1", isZoomed: false, trueFullscreenStyle, fullRect, monitor));

        // 桌面壳窗口永不判全屏
        Assert.False(SelectionWatcher.IsFullscreenWindow("WorkerW", isZoomed: false, trueFullscreenStyle, fullRect, monitor));
    }

    [Fact]
    public void IsPointInSource_accepts_owned_popups_and_same_process_overlays()
    {
        var fg = new IntPtr(0x1000);
        var popup = new IntPtr(0x2000);
        var otherApp = new IntPtr(0x3000);

        Assert.True(SelectionWatcher.IsPointInSource(fg, fg, 100, fg, 100));
        // Word/Edge 划词时弹出自带迷你工具条或 tooltip：GA_ROOT 是弹层，但 GA_ROOTOWNER 或 PID 属于同一来源程序
        Assert.True(SelectionWatcher.IsPointInSource(popup, fg, 100, fg, 100));
        Assert.True(SelectionWatcher.IsPointInSource(popup, popup, 100, fg, 100));
        // 其他无关窗口：必须拒绝
        Assert.False(SelectionWatcher.IsPointInSource(otherApp, otherApp, 200, fg, 100));
    }

    [Fact]
    public async Task UiaClient_separates_cold_start_from_request_timeout_and_recovers_after_hang()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "suizhai-uia-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var log = new DiagnosticLog(tempDir);
            var script = Path.Combine(tempDir, "fake-uia-host.ps1");
            // 模拟：进程冷启动需要 350ms（超过单次请求 200ms 超时）；收到 "hang" 时卡死，收到 "sel" 时立刻返回选中文本
            File.WriteAllText(script, """
                Start-Sleep -Milliseconds 350
                [Console]::Out.WriteLine('{"Text":"ready"}')
                [Console]::Out.Flush()
                while ($null -ne ($line = [Console]::In.ReadLine())) {
                    if ($line -match '"Op":"hang"') {
                        Start-Sleep -Seconds 5
                    } elseif ($line -match '"Op":"ping"') {
                        [Console]::Out.WriteLine('{"Text":"pong"}')
                        [Console]::Out.Flush()
                    } else {
                        [Console]::Out.WriteLine('{"Text":"captured-selection"}')
                        [Console]::Out.Flush()
                    }
                }
                """, new UTF8Encoding(false));

            var encoding = new UTF8Encoding(false);
            ProcessStartInfo MakeStartInfo() => new("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\"")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
                StandardInputEncoding = encoding,
                StandardOutputEncoding = encoding,
            };

            using var client = new UiaClient(log, MakeStartInfo, startupTimeoutMs: 4000);

            // 单次请求超时 200ms 小于冷启动 350ms：旧实现会在这里直接超时并杀掉子进程陷入死循环，新实现应等就绪后顺利返回
            var first = await client.RequestAsync("sel", 0, timeoutMs: 200, x: 100, y: 200);
            Assert.Equal("captured-selection", first);

            // 模拟第三方 COM 卡死导致单次请求超时
            var hung = await client.RequestAsync("hang", 0, timeoutMs: 150);
            Assert.Null(hung);

            // 超时后下一次选区请求应自动重连并成功，不再陷入连续超时
            var recovered = await client.RequestAsync("sel", 0, timeoutMs: 200, x: 100, y: 200);
            Assert.Equal("captured-selection", recovered);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
