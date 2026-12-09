using System.Diagnostics;
using System.Runtime.InteropServices;
using Suizhai.Native;
using static Suizhai.Native.NativeMethods;

namespace Suizhai.Capture;

internal static class KeyboardInput
{
    const ushort VK_CONTROL = 0x11, VK_INSERT = 0x2D, VK_C = 0x43;

    // 未分配的虚拟键，用来"打断"单独松开 Alt/Win 时触发菜单栏或开始菜单
    const ushort VK_DUMMY = 0xE8;

    static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>
    /// 等快捷键涉及的键全部松开。用户按着 Ctrl+Alt+S 时直接发 Ctrl+C，
    /// 目标程序收到的会是 Ctrl+Alt+C，既复制不到还可能触发别的功能。
    /// </summary>
    public static async Task<bool> WaitForReleaseAsync(IReadOnlyList<int> keys, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (keys.Any(IsDown))
        {
            if (sw.ElapsedMilliseconds > timeoutMs) return false;
            await Task.Delay(10);
        }
        return true;
    }

    /// <summary>超时后仍按着的键，补发抬起事件。</summary>
    public static void ForceRelease(IReadOnlyList<int> keys)
    {
        var held = keys.Where(IsDown).Select(k => (ushort)k).ToList();
        if (held.Count == 0) return;
        var inputs = new List<INPUT> { Key(VK_DUMMY, false), Key(VK_DUMMY, true) };
        inputs.AddRange(held.Select(k => Key(k, true)));
        Send(inputs);
    }

    /// <summary>发送复制快捷键。终端里 Ctrl+C 没有选区时会中断程序，所以改用 Ctrl+Insert。</summary>
    public static bool SendCopy(bool useCtrlInsert)
    {
        var key = useCtrlInsert ? VK_INSERT : VK_C;
        return Send([Key(VK_CONTROL, false), Key(key, false), Key(key, true), Key(VK_CONTROL, true)]);
    }

    /// <summary>发送 Ctrl+V。</summary>
    public static bool SendPaste()
    {
        const ushort VK_V = 0x56;
        return Send([Key(VK_CONTROL, false), Key(VK_V, false), Key(VK_V, true), Key(VK_CONTROL, true)]);
    }

    static bool Send(IList<INPUT> inputs) =>
        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>()) == inputs.Count;

    static INPUT Key(ushort vk, bool up)
    {
        uint flags = up ? KEYEVENTF_KEYUP : 0;
        if (vk is VK_INSERT or 0x5B or 0x5C) flags |= KEYEVENTF_EXTENDEDKEY;
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)MapVirtualKeyW(vk, 0), dwFlags = flags } },
        };
    }
}
