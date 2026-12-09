using System.ComponentModel;
using System.Diagnostics;
using Suizhai.Core.Markup;

namespace Suizhai.Ui;

/// <summary>
/// 统一的外部链接、文件夹与文件打开入口：强制校验协议白名单与本地路径，使用安全参数传递并统一捕获系统异常。
/// </summary>
internal static class ShellLaunch
{
    public static string? OpenUrl(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return "无效的链接。";
        var trimmed = address.Trim();
        if (trimmed.Any(char.IsControl) || !LiteMarkdown.IsSafeUrl(trimmed))
            return "出于安全限制，仅允许打开 http、https 或 mailto 链接。";
        try
        {
            Process.Start(new ProcessStartInfo(trimmed) { UseShellExecute = true });
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return ex.Message;
        }
    }

    public static string? OpenFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "文件夹路径为空。";
        try
        {
            var full = Path.GetFullPath(folder);
            if (full.IndexOfAny(['"', '\r', '\n', '\0']) >= 0 || !Directory.Exists(full))
                return "找不到目标文件夹。";
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(full);
            Process.Start(psi);
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or IOException)
        {
            return ex.Message;
        }
    }

    public static string? RevealFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return "文件路径为空。";
        try
        {
            var full = Path.GetFullPath(filePath);
            if (full.IndexOfAny(['"', '\r', '\n', '\0']) >= 0 || !File.Exists(full))
                return "找不到目标文件。";
            // explorer.exe 的 /select, 语法要求路径紧跟在逗号后，已前置拒绝引号和控制字符
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{full}\"") { UseShellExecute = false });
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or IOException)
        {
            return ex.Message;
        }
    }

    public static string? OpenInNotepad(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return "文件路径为空。";
        try
        {
            var full = Path.GetFullPath(filePath);
            if (!File.Exists(full)) return "找不到目标文件。";
            var psi = new ProcessStartInfo("notepad.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(full);
            Process.Start(psi);
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or IOException)
        {
            return ex.Message;
        }
    }

    public static string? OpenDocument(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return "文件路径为空。";
        try
        {
            var full = Path.GetFullPath(filePath);
            if (!File.Exists(full)) return "找不到目标文件。";
            try
            {
                Process.Start(new ProcessStartInfo(full) { UseShellExecute = true });
                return null;
            }
            catch (Win32Exception)
            {
                return OpenInNotepad(full);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or IOException)
        {
            return ex.Message;
        }
    }
}
