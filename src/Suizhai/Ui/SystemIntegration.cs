using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32;

namespace Suizhai.Ui;

/// <summary>开机自启（当前用户的 Run 注册表项）和快捷方式。</summary>
internal static class SystemIntegration
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "Suizhai";

    static string ExePath => Environment.ProcessPath!;

    /// <summary>开机启动时只进托盘，不弹出摘录库。</summary>
    static string RunCommand => $"\"{ExePath}\" --tray";

    public static bool IsAutoStartEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunName) is string;
    }

    public static void SetAutoStart(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(RunName, RunCommand);
        else if (key.GetValue(RunName) is not null) key.DeleteValue(RunName);
    }

    /// <summary>程序被挪到别的文件夹后，已开启的自启项还指向旧路径，启动时顺手改成当前路径。</summary>
    public static void RefreshAutoStartPath()
    {
#if !DEBUG && !PERF
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue(RunName) is string current && !string.Equals(current, RunCommand, StringComparison.OrdinalIgnoreCase))
            key.SetValue(RunName, RunCommand);
#endif
    }

    /// <summary>在桌面和开始菜单创建（或更新）快捷方式，返回创建的路径。</summary>
    public static List<string> CreateShortcuts()
    {
        var created = new List<string>();
        foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
        {
            var path = Path.Combine(Environment.GetFolderPath(folder), "随摘.lnk");
            var link = (IShellLinkW)new ShellLink();
            link.SetPath(ExePath);
            link.SetWorkingDirectory(Path.GetDirectoryName(ExePath)!);
            link.SetIconLocation(ExePath, 0);
            link.SetDescription("随摘：选中文字，随手收进知识库");
            ((IPersistFile)link).Save(path, true);
            Marshal.ReleaseComObject(link);
            created.Add(path);
        }
        return created;
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder file, int max, IntPtr findData, int flags);
        void GetIDList(out IntPtr idl);
        void SetIDList(IntPtr idl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int max, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
        void Resolve(IntPtr hwnd, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
