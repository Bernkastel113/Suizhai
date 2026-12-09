using System.Windows;
using System.Windows.Interop;
using static Suizhai.Native.NativeMethods;

namespace Suizhai.Ui;

internal static class WindowHelper
{
    /// <summary>标题栏用配色里的纸面色（CaptionColor），和窗口内容连成一体。Windows 10 不支持时静默忽略。</summary>
    public static void ApplyCaptionColor(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || window.WindowStyle == WindowStyle.None) return;
        // 深色主题：标题栏按钮（最小化、关闭）和窗口阴影也用深色
        var dark = ThemeService.IsDark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        var caption = ColorRef(window, "CaptionColor", 0x00F3F8FA);
        var border = ColorRef(window, "CaptionBorderColor", 0x00D5E0E4);
        var text = ColorRef(window, "CaptionTextColor", 0x0022241E);
        DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
        DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref text, sizeof(int));
    }

    /// <summary>资源里的颜色转成 COLORREF（0x00BBGGRR）。</summary>
    static int ColorRef(Window window, string key, int fallback) =>
        window.TryFindResource(key) is System.Windows.Media.Color c ? c.R | c.G << 8 | c.B << 16 : fallback;

    /// <summary>把窗口放到参考窗口所在显示器的工作区中间偏上（按物理像素计算，适配不同缩放的多显示器）。</summary>
    public static void PlaceOnMonitorOf(Window window, IntPtr reference)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var monitor = MonitorFromWindow(reference != IntPtr.Zero ? reference : hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(monitor, ref info) || !GetWindowRect(hwnd, out var rect)) return;
        var work = info.rcWork;
        int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
        var x = work.Left + Math.Max(0, (work.Right - work.Left - w) / 2);
        var y = work.Top + Math.Max(0, (work.Bottom - work.Top - h) / 3);
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>窗口和最近的显示器工作区重叠不到 160×120 像素（例如那块显示器已经拔掉），基本看不见、也拖不回来。</summary>
    public static bool IsMostlyOffscreen(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect)) return false;
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref info)) return false;
        var work = info.rcWork;
        var w = Math.Min(rect.Right, work.Right) - Math.Max(rect.Left, work.Left);
        var h = Math.Min(rect.Bottom, work.Bottom) - Math.Max(rect.Top, work.Top);
        return w < 160 || h < 120 || rect.Top < work.Top - 8;
    }

    /// <summary>
    /// 窗口显示后调用：如果超出所在显示器的工作区就缩小，然后放到工作区中间。
    /// 不同显示器缩放比例不同（例如 150% 和 200%），默认尺寸在小工作区上可能放不下。
    /// </summary>
    public static void FitAndCenter(Window window, double verticalRatio = 0.5)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref info)) return;
        var work = info.rcWork;
        var scale = GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0) scale = 1;

        // 四周至少留 12 个逻辑像素
        var maxWidth = (work.Right - work.Left) / scale - 24;
        var maxHeight = (work.Bottom - work.Top) / scale - 24;
        if (window.ActualWidth > maxWidth)
        {
            window.MinWidth = Math.Min(window.MinWidth, maxWidth);
            window.Width = maxWidth;
        }
        if (window.ActualHeight > maxHeight)
        {
            window.MinHeight = Math.Min(window.MinHeight, maxHeight);
            window.Height = maxHeight;
        }
        window.UpdateLayout();

        if (!GetWindowRect(hwnd, out var rect)) return;
        int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
        var x = work.Left + Math.Max(0, (work.Right - work.Left - w) / 2);
        var y = work.Top + Math.Max(0, (int)((work.Bottom - work.Top - h) * verticalRatio));
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>
    /// 把窗口切到前台。提取时发送过模拟按键，"最后一次输入"已属于目标程序，
    /// 普通 SetForegroundWindow 可能被系统拒绝，失败时临时挂接前台线程的输入队列再试。
    /// </summary>
    public static void ForceForeground(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        window.Activate();
        if (GetForegroundWindow() == hwnd) return;

        var foreground = GetForegroundWindow();
        var fgThread = GetWindowThreadProcessId(foreground, out _);
        var ownThread = GetCurrentThreadId();
        var attached = fgThread != ownThread && AttachThreadInput(fgThread, ownThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
            window.Activate();
        }
        finally
        {
            if (attached) AttachThreadInput(fgThread, ownThread, false);
        }
    }

    /// <summary>把焦点还给原来的窗口（窗口已关闭或最小化时不处理）。</summary>
    public static void ReturnFocus(IntPtr target)
    {
        if (target != IntPtr.Zero && IsWindow(target) && !IsIconic(target)) SetForegroundWindow(target);
    }
}
