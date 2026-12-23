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
        _hook.Recovered += OnHookRecovered;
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
        _detector.DoubleClickDistance = Math.Max(6, Math.Max(GetSystemMetrics(SM_CXDOUBLECLK), GetSystemMetrics(SM_CYDOUBLECLK)));

        if (!s.ToolbarEnabled || (!s.ToolbarOnDrag && !s.ToolbarOnDoubleClick))
        {
            _hook.Stop();
            _detector.Reset();
            _gestureActive = false;
            _toolbar.HideNow();
            return true;
        }
        if (_hook.IsRunning) return true;
        var ok = _hook.Start();
        _services.Log.Event("toolbar", ok ? "hook started" : "hook failed");
        return ok;
    }

    void OnHookRecovered(string reason)
    {
        _gestureVersion++;
        _gestureActive = false;
        _detector.Reset();
        UpdateKeyListening();
        _services.Log.Event("toolbar", $"hook recovered reason={reason}");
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
                if (e.SawTextDuringDrag) _detector.NoteDragCursor(CursorKind.Text);
                if (_detector.MouseUp(e.X, e.Y, e.Time, e.Cursor) is { } gesture)
                    App.Current.SafeFireAndForget(
                        HandleGestureAsync(gesture, _detector.EffectiveCursor, _detector.DownX, _detector.DownY, e.X, e.Y),
                        "selection");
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

    async Task HandleGestureAsync(SelectionGesture gesture, CursorKind cursor, int downX, int downY, int x, int y)
    {
        var version = ++_gestureVersion;
        try
        {
            await Task.Delay(Math.Clamp(_services.Settings.ToolbarDelayMs, 0, 2000));
            // 期间又有新的点击、按键，或者主鼠标键又按下了（例如继续拖动），就放弃这一次
            var primaryButton = GetSystemMetrics(SM_SWAPBUTTON) != 0 ? 0x02 : 0x01;
            if (version != _gestureVersion || (GetAsyncKeyState(primaryButton) & 0x8000) != 0) return;
            if (IsSuspended?.Invoke() == true) return;

            var source = SourceWindow.FromForeground();
            if (source.Hwnd == IntPtr.Zero || source.IsOwnProcess) return;
            if (!IsGestureInSource(gesture, downX, downY, x, y, source)) return;
            if (_services.Settings.IsToolbarExcluded(source.ProcessName)) return;
            if (_services.Settings.ToolbarSkipFullscreen && IsFullscreen(source.Hwnd)) return;

            var prefetch = _services.Capture.ReadSelectionAsync(600, x, y);
            if (cursor != CursorKind.Text)
            {
                // 程序自绘的光标（画笔、自定义指针）无法判断是不是在选字：确认读到了选区才显示，避免画图时误弹
                var text = await prefetch;
                if (version != _gestureVersion || string.IsNullOrWhiteSpace(text)) return;
                if (IsSuspended?.Invoke() == true || !IsStillForeground(source.Hwnd)) return;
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

    static bool IsStillForeground(IntPtr sourceHwnd)
    {
        var fg = GetForegroundWindow();
        return fg == sourceHwnd || (fg != IntPtr.Zero && GetAncestor(fg, GA_ROOTOWNER) == sourceHwnd);
    }

    static bool IsGestureInSource(SelectionGesture gesture, int downX, int downY, int upX, int upY, SourceWindow source)
    {
        if (IsPointInSourceAt(upX, upY, source)) return true;
        // 拖选常在行尾或窗口边缘略微滑出窗口外才松手：只要起点在当前前台窗口内、终点不在随摘窗口上即可
        return gesture == SelectionGesture.Drag
            && !IsOwnWindowAt(upX, upY)
            && IsPointInSourceAt(downX, downY, source);
    }

    static bool IsPointInSourceAt(int x, int y, SourceWindow source)
    {
        var hwnd = WindowFromPoint(new POINT { X = x, Y = y });
        if (hwnd == IntPtr.Zero) return false;
        var root = GetAncestor(hwnd, GA_ROOT);
        var rootOwner = GetAncestor(hwnd, GA_ROOTOWNER);
        GetWindowThreadProcessId(root != IntPtr.Zero ? root : hwnd, out var pid);
        return IsPointInSource(root, rootOwner, pid, source.Hwnd, source.ProcessId);
    }

    /// <summary>判断某一点命中的窗口是否属于前台来源窗口（含其附属浮条、提示框、同进程弹层）。</summary>
    internal static bool IsPointInSource(IntPtr pointRoot, IntPtr pointRootOwner, uint pointPid, IntPtr sourceHwnd, uint sourcePid)
    {
        if (sourceHwnd == IntPtr.Zero || pointRoot == IntPtr.Zero) return false;
        return pointRoot == sourceHwnd
            || pointRootOwner == sourceHwnd
            || (sourcePid != 0 && pointPid == sourcePid);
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

    /// <summary>窗口铺满整个显示器（游戏、全屏视频、演示），桌面及最大化的普通桌面窗口除外。</summary>
    static bool IsFullscreen(IntPtr hwnd)
    {
        var cls = new StringBuilder(64);
        GetClassName(hwnd, cls, cls.Capacity);
        var style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (!GetWindowRect(hwnd, out var r) || !GetMonitorInfoW(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref info)) return false;
        return IsFullscreenWindow(cls.ToString(), IsZoomed(hwnd), style, r, info.rcMonitor);
    }

    /// <summary>纯规则判定是否全屏，便于单元测试验证无原生标题栏的最大化 Electron 窗口（如 ChatGPT）不被误判。</summary>
    internal static bool IsFullscreenWindow(string className, bool isZoomed, long style, RECT windowRect, RECT monitorRect)
    {
        if (className is "Progman" or "WorkerW") return false;
        // 任务栏自动隐藏或副屏无任务栏时，普通最大化窗口（包括无 WS_CAPTION 但带 WS_THICKFRAME 的现代自绘标题栏窗）会覆满整屏，不是全屏游戏/演示
        if (isZoomed && ((style & WS_THICKFRAME) != 0 || (style & WS_CAPTION) == WS_CAPTION)) return false;
        return windowRect.Left <= monitorRect.Left && windowRect.Top <= monitorRect.Top
            && windowRect.Right >= monitorRect.Right && windowRect.Bottom >= monitorRect.Bottom;
    }

    public void Dispose() => _hook.Dispose();
}
