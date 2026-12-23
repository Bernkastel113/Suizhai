using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Interop.UIAutomationClient;

namespace Suizhai.Capture;

internal sealed record UiaRequest(string Op, long Hwnd, int? X = null, int? Y = null);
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
    const int MaxAncestorDepth = 32;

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
        // 先发出就绪信号，让主进程把单文件冷启动耗时与单次 UIA 查询超时区分开，避免冷启动超时死循环
        output.WriteLine(JsonSerializer.Serialize(new UiaResponse("ready")));
        while (input.ReadLine() is { } line)
        {
            string? text = null;
            try
            {
                var request = JsonSerializer.Deserialize<UiaRequest>(line);
                text = request?.Op switch
                {
                    "ping" => "pong",
                    "sel" => ReadSelection(uia, ownerPid, request.X, request.Y),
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

    /// <summary>
    /// 读取选区文字：先查焦点控件及其祖先，若无非空选区且给出了鼠标坐标，则再查鼠标位置控件及其祖先
    /// （聊天/网页应用里键盘焦点常留在底部输入框，而用户在上方消息区划词）。
    /// </summary>
    static string? ReadSelection(IUIAutomation uia, int ownerPid, int? x, int? y)
    {
        string? focusedResult = null;
        try
        {
            focusedResult = ReadSelectionFromElement(uia, uia.GetFocusedElement(), ownerPid);
            if (!string.IsNullOrWhiteSpace(focusedResult)) return focusedResult;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException
            or UnauthorizedAccessException or NotImplementedException)
        {
        }

        if (x is { } px && y is { } py)
        {
            try
            {
                var pointResult = ReadSelectionFromElement(uia, uia.ElementFromPoint(new tagPOINT { x = px, y = py }), ownerPid);
                if (!string.IsNullOrWhiteSpace(pointResult)) return pointResult;
                focusedResult ??= pointResult;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException
                or UnauthorizedAccessException or NotImplementedException)
            {
            }
        }
        return focusedResult;
    }

    /// <summary>沿同进程祖先链查找带非空选区的 TextPattern；遇到空选区控件时不提前截断，继续向上查找文档容器。</summary>
    static string? ReadSelectionFromElement(IUIAutomation uia, IUIAutomationElement? element, int ownerPid)
    {
        if (element is null) return null;
        var pid = element.CurrentProcessId;
        if (pid == ownerPid || pid == Environment.ProcessId) return null;

        var walker = uia.ControlViewWalker;
        string? emptyFallback = null;
        for (var depth = 0; element is not null && depth < MaxAncestorDepth; depth++)
        {
            if (element.CurrentProcessId != pid) break;
            if (element.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) is IUIAutomationTextPattern pattern
                && pattern.SupportedTextSelection != SupportedTextSelection.SupportedTextSelection_None)
            {
                var ranges = pattern.GetSelection();
                if (ranges is not null)
                {
                    var parts = new List<string>();
                    for (var i = 0; i < ranges.Length; i++)
                    {
                        if (ranges.GetElement(i)?.GetText(MaxChars) is { } chunk) parts.Add(chunk);
                    }
                    var text = string.Join("\n", parts);
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
                emptyFallback ??= "";
            }
            element = walker.GetParentElement(element);
        }
        return emptyFallback;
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
