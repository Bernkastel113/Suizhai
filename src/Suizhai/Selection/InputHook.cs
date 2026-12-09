using System.Runtime.InteropServices;
using System.Windows.Threading;
using Suizhai.Core.Selection;
using static Suizhai.Native.NativeMethods;

namespace Suizhai.Selection;

internal enum MouseAction { LeftDown, LeftUp, OtherButton, Wheel }

internal readonly record struct MouseEvent(MouseAction Action, int X, int Y, long Time, CursorKind Cursor);

/// <summary>
/// 全局低级鼠标与键盘钩子（WH_MOUSE_LL / WH_KEYBOARD_LL），运行在独立消息循环线程中。
/// 安全与隐私边界（供开源安全审计）：
/// 1. 绝不拦截、修改或记录任何用户输入，所有回调均无条件调用 CallNextHookEx。
/// 2. 键盘回调仅检查非注入标记并触发无参 KeyDown 事件用于隐藏划词浮条，绝不读取虚拟键码、扫描码或任何输入字符。
/// 3. 在设置或托盘关闭「划词工具条」时，由 SelectionWatcher.Stop() 立即卸载全部钩子。
/// </summary>
internal sealed class InputHook : IDisposable
{
    readonly Dispatcher _ui;
    readonly HookProc _mouseProc;
    readonly HookProc _keyboardProc;
    Thread? _thread;
    uint _threadId;
    IntPtr _mouseHook, _keyboardHook;

    // 系统标准光标的句柄是共享的，可以直接比较
    static readonly IntPtr IBeam = LoadCursorW(IntPtr.Zero, 32513);
    static readonly IntPtr[] PointerCursors = new[] { 32512, 32514, 32515, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651 }
        .Select(id => LoadCursorW(IntPtr.Zero, id)).Where(h => h != IntPtr.Zero).ToArray();

    public event Action<MouseEvent>? Mouse;

    /// <summary>物理按键（不含程序模拟的按键）。</summary>
    public event Action? KeyDown;

    /// <summary>仅当手势识别中或工具条可见时才需要向 UI 线程投递键盘事件，避免空闲打字频繁唤醒 UI 线程。</summary>
    public volatile bool NotifyKeyDown;

    public bool IsRunning => _thread is { IsAlive: true };

    public InputHook(Dispatcher ui)
    {
        _ui = ui;
        _mouseProc = MouseCallback;
        _keyboardProc = KeyboardCallback;
    }

    public bool Start()
    {
        if (IsRunning) return true;
        _thread = null;
        using var ready = new ManualResetEventSlim();
        var ok = false;
        _thread = new Thread(() =>
        {
            try
            {
                _threadId = Native.NativeMethods.GetCurrentThreadId();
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
                while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0) { }
            }
            finally
            {
                if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
                if (_keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(_keyboardHook);
                _mouseHook = _keyboardHook = IntPtr.Zero;
            }
        }) { IsBackground = true, Name = "Suizhai Input Hook" };
        _thread.Start();
        ready.Wait();
        if (!ok) _thread = null;
        return ok;
    }

    public void Stop()
    {
        var thread = _thread;
        if (thread is null) return;
        PostThreadMessageW(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        thread.Join(1000);
        _thread = null;
    }

    IntPtr MouseCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0)
            {
                var message = (int)wParam;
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
                    var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    var cursor = a == MouseAction.LeftDown ? CurrentCursorKind() : CursorKind.Other;
                    var e = new MouseEvent(a, data.pt.X, data.pt.Y, Environment.TickCount64, cursor);
                    _ui.BeginInvoke(() => Mouse?.Invoke(e));
                }
            }
        }
        catch { }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    IntPtr KeyboardCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0 && NotifyKeyDown && (int)wParam is WM_KEYDOWN or WM_SYSKEYDOWN)
            {
                var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                // 随摘自己发送的复制键是模拟输入，不应让工具条消失
                if ((data.flags & LLKHF_INJECTED) == 0) _ui.BeginInvoke(() => KeyDown?.Invoke());
            }
        }
        catch { }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    static CursorKind CurrentCursorKind()
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref info) || info.hCursor == IntPtr.Zero) return CursorKind.Other;
        if (info.hCursor == IBeam) return CursorKind.Text;
        return PointerCursors.Contains(info.hCursor) ? CursorKind.Pointer : CursorKind.Other;
    }

    public void Dispose() => Stop();
}
