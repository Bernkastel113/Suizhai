using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;
using Suizhai.Capture;
using Suizhai.Core.Selection;
using static Suizhai.Native.NativeMethods;

namespace Suizhai.Selection;

internal enum MouseAction { LeftDown, LeftUp, OtherButton, Wheel }

internal readonly record struct MouseEvent(
    MouseAction Action,
    int X,
    int Y,
    long Time,
    CursorKind Cursor,
    bool SawTextDuringDrag = false);

/// <summary>
/// 全局低级鼠标与键盘钩子（WH_MOUSE_LL / WH_KEYBOARD_LL），运行在独立消息循环线程中。
/// 安全与隐私边界（供开源安全审计）：
/// 1. 绝不拦截、修改或记录任何用户输入，所有回调均无条件调用 CallNextHookEx。
/// 2. 键盘回调仅检查非注入标记并触发无参 KeyDown 事件用于隐藏划词浮条，绝不读取虚拟键码、扫描码或任何输入字符。
/// 3. 在设置或托盘关闭「划词工具条」时，由 SelectionWatcher.Stop() 立即卸载全部钩子。
/// 可靠性设计：
/// - 钩子回调不触碰 WPF Dispatcher 锁，只写入无锁队列并唤醒中继线程，避免触发 Windows LowLevelHooksTimeout（默认 300ms）被静默摘钩。
/// - 内置低频看门狗与休眠/解锁监听：一旦检测到系统静默移除钩子，自动重装恢复。
/// </summary>
internal sealed class InputHook : IDisposable
{
    readonly record struct InputSignal(bool IsKey, MouseEvent Mouse);

    const int DragCursorSampleIntervalMs = 40;
    static readonly int[] PointerCursorIds = [32512, 32514, 32515, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651];

    readonly Dispatcher _ui;
    readonly HookProc _mouseProc;
    readonly HookProc _keyboardProc;
    readonly ConcurrentQueue<InputSignal> _signals = new();
    readonly AutoResetEvent _relayWake = new(false);
    readonly Action _drainAction;
    readonly HookHealthMonitor _health = new();
    readonly DispatcherTimer _watchdog;

    Thread? _thread;
    Thread? _relayThread;
    volatile uint _threadId;
    volatile bool _stopping;
    bool _enabled;
    bool _systemEventsSubscribed;
    IntPtr _mouseHook, _keyboardHook;
    int _relayPending;
    long _lastMouseTick;
    long _lastRecoverAttemptTick = long.MinValue;

    // 仅在钩子单线程上访问：跟踪按下左键拖选期间是否经过文本光标
    bool _leftDown;
    bool _sawTextDuringDrag;
    long _lastDragSampleTick;

    public event Action<MouseEvent>? Mouse;

    /// <summary>物理按键（不含程序模拟的按键）。</summary>
    public event Action? KeyDown;

    /// <summary>钩子被系统静默移除或休眠解锁后自动恢复时触发，参数为恢复原因。</summary>
    public event Action<string>? Recovered;

    /// <summary>仅当手势识别中或工具条可见时才需要向 UI 线程投递键盘事件，避免空闲打字频繁唤醒 UI 线程。</summary>
    public volatile bool NotifyKeyDown;

    public bool IsRunning => _enabled && _thread is { IsAlive: true };

    public InputHook(Dispatcher ui)
    {
        _ui = ui;
        _mouseProc = MouseCallback;
        _keyboardProc = KeyboardCallback;
        _drainAction = DrainSignals;
        _watchdog = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromSeconds(3) };
        _watchdog.Tick += (_, _) => CheckHealth();
    }

    public bool Start()
    {
        if (IsRunning) return true;
        StopThreads();
        _enabled = true;
        if (!StartThreads())
        {
            _enabled = false;
            return false;
        }
        _health.Reset(Volatile.Read(ref _lastMouseTick));
        _watchdog.Start();
        SubscribeSystemEvents();
        return true;
    }

    public void Stop()
    {
        _enabled = false;
        _watchdog.Stop();
        UnsubscribeSystemEvents();
        StopThreads();
        while (_signals.TryDequeue(out _)) { }
    }

    bool StartThreads()
    {
        _stopping = false;
        _leftDown = false;
        _sawTextDuringDrag = false;
        _relayPending = 0;
        _relayWake.Reset();
        Volatile.Write(ref _lastMouseTick, Environment.TickCount64);

        _relayThread = new Thread(RelayLoop) { IsBackground = true, Name = "Suizhai Input Relay" };
        _relayThread.Start();

        using var ready = new ManualResetEventSlim();
        var ok = false;
        _thread = new Thread(() =>
        {
            try
            {
                _threadId = GetCurrentThreadId();
                // 先强制创建当前线程消息队列，确保 Start 返回后立即可被 PostThreadMessageW(WM_QUIT) 唤醒
                PeekMessageW(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE);
                var module = GetModuleHandleW(null);
                _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
                _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, module, 0);
                ok = _mouseHook != IntPtr.Zero;
                if (!ok && _keyboardHook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_keyboardHook);
                    _keyboardHook = IntPtr.Zero;
                }
            }
            finally
            {
                ready.Set();
            }
            if (!ok) return;
            try
            {
                while (GetMessageW(out _, IntPtr.Zero, 0, 0) > 0) { }
            }
            finally
            {
                if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
                if (_keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(_keyboardHook);
                _mouseHook = _keyboardHook = IntPtr.Zero;
            }
        }) { IsBackground = true, Name = "Suizhai Input Hook", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        ready.Wait();
        if (!ok) StopThreads();
        return ok;
    }

    void StopThreads()
    {
        _stopping = true;
        var thread = _thread;
        _thread = null;
        if (thread is not null)
        {
            var tid = _threadId;
            if (tid != 0) PostThreadMessageW(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            thread.Join(1000);
        }
        _threadId = 0;

        var relay = _relayThread;
        _relayThread = null;
        if (relay is not null)
        {
            _relayWake.Set();
            relay.Join(1000);
        }
        _leftDown = false;
        _sawTextDuringDrag = false;
    }

    void RelayLoop()
    {
        while (!_stopping)
        {
            _relayWake.WaitOne();
            if (_stopping) break;
            if (Interlocked.Exchange(ref _relayPending, 0) != 0 && !_ui.HasShutdownStarted)
                _ui.BeginInvoke(_drainAction);
        }
    }

    void DrainSignals()
    {
        if (!_enabled)
        {
            while (_signals.TryDequeue(out _)) { }
            return;
        }
        while (_signals.TryDequeue(out var signal))
        {
            if (signal.IsKey) KeyDown?.Invoke();
            else Mouse?.Invoke(signal.Mouse);
        }
    }

    void Enqueue(InputSignal signal)
    {
        _signals.Enqueue(signal);
        if (Interlocked.Exchange(ref _relayPending, 1) == 0) _relayWake.Set();
    }

    unsafe IntPtr MouseCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0)
            {
                var now = Environment.TickCount64;
                Volatile.Write(ref _lastMouseTick, now);

                var message = (int)wParam;
                if (message == WM_MOUSEMOVE)
                {
                    if (_leftDown && !_sawTextDuringDrag && now - _lastDragSampleTick >= DragCursorSampleIntervalMs)
                    {
                        _lastDragSampleTick = now;
                        if (CurrentCursorKind() == CursorKind.Text) _sawTextDuringDrag = true;
                    }
                    return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                }

                MouseAction? action = message switch
                {
                    WM_LBUTTONDOWN => MouseAction.LeftDown,
                    WM_LBUTTONUP => MouseAction.LeftUp,
                    WM_RBUTTONDOWN or WM_MBUTTONDOWN => MouseAction.OtherButton,
                    WM_MOUSEWHEEL or WM_MOUSEHWHEEL => MouseAction.Wheel,
                    _ => null,
                };
                if (action is { } a)
                {
                    var data = *(MSLLHOOKSTRUCT*)lParam;
                    CursorKind cursor;
                    var sawText = false;
                    switch (a)
                    {
                        case MouseAction.LeftDown:
                            cursor = CurrentCursorKind();
                            _leftDown = true;
                            _sawTextDuringDrag = cursor == CursorKind.Text;
                            _lastDragSampleTick = now;
                            sawText = _sawTextDuringDrag;
                            break;
                        case MouseAction.LeftUp:
                            cursor = CurrentCursorKind();
                            sawText = _sawTextDuringDrag || cursor == CursorKind.Text;
                            _leftDown = false;
                            _sawTextDuringDrag = false;
                            break;
                        case MouseAction.OtherButton:
                            cursor = CursorKind.Other;
                            _leftDown = false;
                            _sawTextDuringDrag = false;
                            break;
                        default:
                            cursor = CursorKind.Other;
                            break;
                    }
                    Enqueue(new InputSignal(false, new MouseEvent(a, data.pt.X, data.pt.Y, now, cursor, sawText)));
                }
            }
        }
        catch { }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    unsafe IntPtr KeyboardCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0 && NotifyKeyDown && (int)wParam is WM_KEYDOWN or WM_SYSKEYDOWN)
            {
                var data = *(KBDLLHOOKSTRUCT*)lParam;
                // 随摘自己发送的复制键是模拟输入，不应让工具条消失
                if ((data.flags & LLKHF_INJECTED) == 0) Enqueue(new InputSignal(true, default));
            }
        }
        catch { }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    void CheckHealth()
    {
        if (!_enabled) return;
        var now = Environment.TickCount64;
        if (_thread is not { IsAlive: true })
        {
            if (_lastRecoverAttemptTick == long.MinValue || now - _lastRecoverAttemptTick >= 15_000)
                TryRecover("thread-exited");
            return;
        }
        if (!GetCursorPos(out var pt)) return;
        var skip = IsBlockedByUipi(pt);
        if (_health.Check(pt.X, pt.Y, Volatile.Read(ref _lastMouseTick), now, skip))
            TryRecover("silent-drop");
    }

    void TryRecover(string reason)
    {
        if (!_enabled) return;
        _lastRecoverAttemptTick = Environment.TickCount64;
        StopThreads();
        while (_signals.TryDequeue(out _)) { }
        if (StartThreads())
        {
            _health.Reset(Volatile.Read(ref _lastMouseTick));
            Recovered?.Invoke(reason);
        }
    }

    static bool IsBlockedByUipi(POINT pt)
    {
        if (Environment.IsPrivilegedProcess) return false;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return true;
        GetWindowThreadProcessId(fg, out var fgPid);
        if (ProcessInfo.IsElevated(fgPid) == true) return true;
        var under = WindowFromPoint(pt);
        if (under != IntPtr.Zero)
        {
            GetWindowThreadProcessId(under, out var underPid);
            if (underPid != fgPid && ProcessInfo.IsElevated(underPid) == true) return true;
        }
        return false;
    }

    void SubscribeSystemEvents()
    {
        if (_systemEventsSubscribed) return;
        _systemEventsSubscribed = true;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    void UnsubscribeSystemEvents()
    {
        if (!_systemEventsSubscribed) return;
        _systemEventsSubscribed = false;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
    }

    void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume && !_ui.HasShutdownStarted)
            _ui.BeginInvoke(() => TryRecover("power-resume"));
    }

    void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock && !_ui.HasShutdownStarted)
            _ui.BeginInvoke(() => TryRecover("session-unlock"));
    }

    static CursorKind CurrentCursorKind()
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref info) || (info.flags & CURSOR_SHOWING) == 0 || info.hCursor == IntPtr.Zero)
            return CursorKind.Hidden;
        var h = info.hCursor;
        if (h == LoadCursorW(IntPtr.Zero, 32513)) return CursorKind.Text;
        for (var i = 0; i < PointerCursorIds.Length; i++)
        {
            var p = LoadCursorW(IntPtr.Zero, PointerCursorIds[i]);
            if (p != IntPtr.Zero && h == p) return CursorKind.Pointer;
        }
        return CursorKind.Other;
    }

    public void Dispose()
    {
        Stop();
        _relayWake.Dispose();
    }
}
