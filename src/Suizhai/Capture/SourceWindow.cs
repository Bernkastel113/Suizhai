using System.Diagnostics;
using System.Text;
using Suizhai.Native;

namespace Suizhai.Capture;

/// <summary>按下快捷键那一刻的前台窗口。</summary>
public sealed class SourceWindow
{
    public IntPtr Hwnd { get; init; }
    public uint ProcessId { get; init; }
    public string ProcessName { get; init; } = "";
    public string AppName { get; init; } = "";
    public string Title { get; init; } = "";

    public bool IsOwnProcess => ProcessId == (uint)Environment.ProcessId;

    public static SourceWindow FromForeground() => FromHwnd(NativeMethods.GetForegroundWindow());

    /// <summary>屏幕上某一点所在的顶层窗口（截图识字用来判断文字来自哪个程序）。</summary>
    internal static SourceWindow FromPoint(NativeMethods.POINT point)
    {
        var hwnd = NativeMethods.WindowFromPoint(point);
        return FromHwnd(hwnd == IntPtr.Zero ? IntPtr.Zero : NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT));
    }

    public static SourceWindow FromHwnd(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return new SourceWindow();
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);

        var len = NativeMethods.GetWindowTextLengthW(hwnd);
        var title = new StringBuilder(Math.Clamp(len + 1, 1, 2048));
        NativeMethods.GetWindowText(hwnd, title, title.Capacity);

        var path = ProcessInfo.ImagePath(pid);
        var processName = path is null ? "" : Path.GetFileNameWithoutExtension(path);
        var appName = processName;
        if (path is not null)
        {
            try
            {
                var desc = FileVersionInfo.GetVersionInfo(path).FileDescription;
                if (!string.IsNullOrWhiteSpace(desc)) appName = desc.Trim();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return new SourceWindow { Hwnd = hwnd, ProcessId = pid, ProcessName = processName, AppName = appName, Title = title.ToString().Trim() };
    }
}

internal static class ProcessInfo
{
    public static string? ImagePath(uint pid)
    {
        var h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var size = 1024;
            var sb = new StringBuilder(size);
            return NativeMethods.QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { NativeMethods.CloseHandle(h); }
    }

    /// <summary>目标进程是否以管理员权限运行。无法判断时返回 null。</summary>
    public static bool? IsElevated(uint pid)
    {
        if (pid == 0) return null;
        var h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero)
        {
            // 普通权限进程查询高完整性（管理员/系统）进程常返回 ERROR_ACCESS_DENIED
            if (!Environment.IsPrivilegedProcess && System.Runtime.InteropServices.Marshal.GetLastWin32Error() == NativeMethods.ERROR_ACCESS_DENIED)
                return true;
            return null;
        }
        try
        {
            if (!NativeMethods.OpenProcessToken(h, NativeMethods.TOKEN_QUERY, out var token))
            {
                if (!Environment.IsPrivilegedProcess && System.Runtime.InteropServices.Marshal.GetLastWin32Error() == NativeMethods.ERROR_ACCESS_DENIED)
                    return true;
                return null;
            }
            try
            {
                return NativeMethods.GetTokenInformation(token, NativeMethods.TokenElevation, out var elevated, sizeof(int), out _)
                    ? elevated != 0
                    : null;
            }
            finally { NativeMethods.CloseHandle(token); }
        }
        finally { NativeMethods.CloseHandle(h); }
    }
}
