using System.Text;
using System.Windows.Threading;
using Suizhai.Capture;
using Suizhai.Core.Selection;
using Suizhai.Ui;
using static Suizhai.Native.NativeMethods;

namespace Suizhai.Selection;

/// <summary>
/// 监听鼠标划词：识别到选字操作后，经过排除程序、全屏、窗口一致性等检查，
/// 在鼠标旁边弹出工具条；同时在后台用 UIA 预读选区，点按钮时能更快拿到文字。
/// 弹出工具条本身不发送任何按键、不碰剪贴板。
/// </summary>
internal sealed class SelectionWatcher : IDisposable
{
    readonly AppServices _services;
    readonly SelectionToolbar _toolbar;
    readonly InputHook _hook;
    readonly SelectionGestureDetector _detector = new();
    int _gestureVersion;

    /// <summary>为 true 时暂不弹出（例如正在执行提取）。</summary>
    public Func<bool>? IsSuspended { get; set; }

    public bool IsRunning => _hook.IsRunning;

    public SelectionWatcher(AppServices services, SelectionToolbar toolbar, Dispatcher dispatcher)
    {
        _services = services;
        _toolbar = toolbar;
        _hook = new InputHook(dispatcher);
        _hook.Mouse += OnMouse;
        _hook.KeyDown += OnKeyDown;
        _toolbar.IsVisibleChanged += (_, _) => UpdateKeyListening();
    }

    void UpdateKeyListening() => _hook.NotifyKeyDown = _toolbar.IsVisible || _gestureActive;
    bool _gestureActive;

    /// <summary>按当前设置启动或停止监听。返回 false 表示需要启动但钩子安装失败。</summary>
    public bool ApplySettings()
    {
        var s = _services.Settings;
        _detector.DetectDrag = s.ToolbarOnDrag;
        _detector.DetectMultiClick = s.ToolbarOnDoubleClick;
        _detector.DoubleClickTime = (int)GetDoubleClickTime();

        if (!s.ToolbarEnabled || (!s.ToolbarOnDrag && !s.ToolbarOnDoubleClick))
        {
            _hook.Stop();
            _toolbar.HideNow();
            return true;
        }
        if (_hook.IsRunning) return true;
        var ok = _hook.Start();
        _services.Log.Event("toolbar", ok ? "hook started" : "hook failed");
        return ok;
    }

    void OnMouse(MouseEvent e)
    {
        switch (e.Action)
        {
            case MouseAction.LeftDown:
                _toolbar.OnMouseDownAt(e.X, e.Y);
                _gestureVersion++;
                // 在工具条或随摘自己的窗口里点击，不参与识别
                if (IsOwnWindowAt(e.X, e.Y)) { _detector.Reset(); _gestureActive = false; UpdateKeyListening(); return; }
                _gestureActive = true;
                UpdateKeyListening();
                _detector.MouseDown(e.X, e.Y, e.Time, e.Cursor);
                break;
            case MouseAction.LeftUp:
                if (_detector.MouseUp(e.X, e.Y, e.Time) is { } gesture)
                    App.Current.SafeFireAndForget(HandleGestureAsync(gesture, _detector.LastDownCursor, e.X, e.Y), "selection");
                else
                {
                    _gestureActive = false;
                    UpdateKeyListening();
                }
                break;
            default:
                _detector.Reset();
                _gestureActive = false;
                UpdateKeyListening();
                _gestureVersion++;
                if (!_toolbar.ContainsPoint(e.X, e.Y)) _toolbar.HideNow();
                break;
        }
    }

    void OnKeyDown()
    {
        _gestureVersion++;
        _gestureActive = false;
        _detector.Reset();
        _toolbar.HideNow();
        UpdateKeyListening();
    }

    async Task HandleGestureAsync(SelectionGesture gesture, CursorKind cursor, int x, int y)
    {
        var version = ++_gestureVersion;
        try
        {
            await Task.Delay(Math.Clamp(_services.Settings.ToolbarDelayMs, 0, 2000));
            // 期间又有新的点击、按键，或者左键又按下了（例如在拖动），就放弃这一次
            if (version != _gestureVersion || (GetAsyncKeyState(0x01) & 0x8000) != 0) return;
            if (IsSuspended?.Invoke() == true) return;

            var source = SourceWindow.FromForeground();
            if (source.Hwnd == IntPtr.Zero || source.IsOwnProcess) return;
            if (RootAt(x, y) != source.Hwnd) return;
            if (_services.Settings.IsToolbarExcluded(source.ProcessName)) return;
            if (_services.Settings.ToolbarSkipFullscreen && IsFullscreen(source.Hwnd)) return;

            var prefetch = _services.Capture.ReadSelectionAsync(600);
            if (cursor != CursorKind.Text)
            {
                // 程序自绘的光标（画笔、自定义指针）无法判断是不是在选字：确认读到了选区才显示，避免画图时误弹
                var text = await prefetch;
                if (version != _gestureVersion || string.IsNullOrWhiteSpace(text)) return;
                if (IsSuspended?.Invoke() == true || GetForegroundWindow() != source.Hwnd) return;
            }
            _toolbar.ShowAt(x, y, source, prefetch, _services.Settings.ToolbarAutoHideSeconds);
            _services.Log.Event("toolbar", $"shown process={source.ProcessName} gesture={gesture}");
        }
        finally
        {
            if (version == _gestureVersion)
            {
                _gestureActive = false;
                UpdateKeyListening();
            }
        }
    }

    static IntPtr RootAt(int x, int y)
    {
        var hwnd = WindowFromPoint(new POINT { X = x, Y = y });
        return hwnd == IntPtr.Zero ? IntPtr.Zero : GetAncestor(hwnd, GA_ROOT);
    }

    static bool IsOwnWindowAt(int x, int y)
    {
        var root = RootAt(x, y);
        if (root == IntPtr.Zero) return false;
        GetWindowThreadProcessId(root, out var pid);
        return pid == Environment.ProcessId;
    }

    /// <summary>窗口铺满整个显示器（游戏、全屏视频、演示），桌面及带标题栏的普通最大化窗口除外。</summary>
    static bool IsFullscreen(IntPtr hwnd)
    {
        var cls = new StringBuilder(64);
        GetClassName(hwnd, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW") return false;
        // 任务栏自动隐藏或副屏无任务栏时，普通最大化窗口的 GetWindowRect 会覆满整块屏幕；排除带标题栏/缩放框的标准最大化窗
        var style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        if (IsZoomed(hwnd) && (style & WS_CAPTION) == WS_CAPTION && (style & WS_THICKFRAME) != 0) return false;
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (!GetWindowRect(hwnd, out var r) || !GetMonitorInfoW(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref info)) return false;
        var m = info.rcMonitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    public void Dispose() => _hook.Dispose();
}
