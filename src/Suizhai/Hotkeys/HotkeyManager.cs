using System.Runtime.InteropServices;
using System.Windows.Interop;
using Suizhai.Native;

namespace Suizhai.Hotkeys;

/// <summary>用一个仅消息窗口注册全局快捷键（RegisterHotKey 不会抢走焦点）。</summary>
public sealed class HotkeyManager : IDisposable
{
    readonly HwndSource _source;
    readonly Dictionary<int, Hotkey> _registered = [];

    public event Action<int>? Pressed;

    public HotkeyManager()
    {
        _source = new HwndSource(new HwndSourceParameters("SuizhaiHotkeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        _source.AddHook(WndProc);
    }

    /// <summary>注册（或替换）快捷键。失败通常是被其他程序占用，返回错误码。</summary>
    public int Register(int id, Hotkey hotkey)
    {
        Unregister(id);
        if (!NativeMethods.RegisterHotKey(_source.Handle, id, hotkey.NativeModifiers | NativeMethods.MOD_NOREPEAT, hotkey.VirtualKey))
            return Marshal.GetLastPInvokeError();
        _registered[id] = hotkey;
        return 0;
    }

    public void Unregister(int id)
    {
        if (_registered.Remove(id)) NativeMethods.UnregisterHotKey(_source.Handle, id);
    }

    public Hotkey? Get(int id) => _registered.GetValueOrDefault(id);

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            Pressed?.Invoke(wParam.ToInt32());
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (var id in _registered.Keys.ToList()) Unregister(id);
        _source.Dispose();
    }
}
