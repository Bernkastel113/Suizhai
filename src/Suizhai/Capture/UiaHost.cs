using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Interop.UIAutomationClient;

namespace Suizhai.Capture;

internal sealed record UiaRequest(string Op, long Hwnd);
internal sealed record UiaResponse(string? Text);

/// <summary>
/// 在辅助进程（Suizhai.exe --uia-host）里运行的 UI Automation 读取端。
/// 某些程序的辅助功能接口出错时可能直接让调用进程崩溃（无法用 try/catch 捕获），
/// 放在单独进程里，崩溃只影响这个辅助进程，主程序会在下次需要时重新启动它。
/// 通过标准输入输出逐行收发 JSON。
/// </summary>
internal static class UiaHost
{
    const int MaxChars = 1_100_000;

    [DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint mode);

    public static void Run(int ownerPid)
    {
        // 崩溃时不弹出系统的"程序已停止工作"对话框
        SetErrorMode(0x0001 | 0x0002);

        IUIAutomation uia;
        try { uia = new CUIAutomation8(); }
        catch (COMException) { uia = new CUIAutomation(); }

        var encoding = new UTF8Encoding(false);
        using var input = new StreamReader(Console.OpenStandardInput(), encoding);
        using var output = new StreamWriter(Console.OpenStandardOutput(), encoding) { AutoFlush = true };
        while (input.ReadLine() is { } line)
        {
            string? text = null;
            try
            {
                var request = JsonSerializer.Deserialize<UiaRequest>(line);
                text = request?.Op switch
                {
                    "ping" => "pong",
                    "sel" => ReadSelection(uia, ownerPid),
                    "url" => ReadBrowserUrl(uia, new IntPtr(request.Hwnd)),
                    _ => null,
                };
            }
            catch (Exception ex) when (ex is COMException or JsonException or InvalidCastException or ArgumentException
                or UnauthorizedAccessException or NotImplementedException)
            {
                text = null;
            }
            output.WriteLine(JsonSerializer.Serialize(new UiaResponse(text)));
        }
    }

    /// <summary>读取焦点控件（或其上层）的文字选区。读不到返回 null，没有选区返回空串。</summary>
    static string? ReadSelection(IUIAutomation uia, int ownerPid)
    {
        var element = uia.GetFocusedElement();
        if (element is null) return null;
        var pid = element.CurrentProcessId;
        if (pid == ownerPid || pid == Environment.ProcessId) return null;

        var walker = uia.ControlViewWalker;
        for (var depth = 0; element is not null && depth < 8; depth++)
        {
            if (element.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) is IUIAutomationTextPattern pattern)
            {
                if (pattern.SupportedTextSelection == SupportedTextSelection.SupportedTextSelection_None) return null;
                var ranges = pattern.GetSelection();
                if (ranges is null) return "";
                var parts = new List<string>();
                for (var i = 0; i < ranges.Length; i++)
                {
                    if (ranges.GetElement(i)?.GetText(MaxChars) is { } chunk) parts.Add(chunk);
                }
                return string.Join("\n", parts);
            }
            element = walker.GetParentElement(element);
        }
        return null;
    }

    /// <summary>尝试读取浏览器地址栏。不保证所有浏览器都能读到。</summary>
    static string? ReadBrowserUrl(IUIAutomation uia, IntPtr hwnd)
    {
        var root = uia.ElementFromHandle(hwnd);
        var condition = uia.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_EditControlTypeId);
        var edit = root?.FindFirst(TreeScope.TreeScope_Descendants, condition);
        if (edit?.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) is not IUIAutomationValuePattern value) return null;
        return NormalizeUrl(value.CurrentValue);
    }

    static string? NormalizeUrl(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Any(char.IsWhiteSpace) || text.Contains('@')) return null;
        if (text.Contains("://", StringComparison.Ordinal))
        {
            return text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                   || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? text
                : null;
        }
        // 地址栏常省略 https://，形如 example.com/path 时补上；排除纯版本号（如 v2.2.0）或过短片段
        var host = text.Split('/')[0];
        var dot = host.LastIndexOf('.');
        if (dot <= 0 || dot >= host.Length - 2) return null;
        var tld = host[(dot + 1)..];
        if (!tld.All(char.IsAsciiLetter)) return null;
        return "https://" + text;
    }
}
