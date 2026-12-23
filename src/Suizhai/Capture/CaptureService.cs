using System.Diagnostics;
using Suizhai.Core.Diagnostics;

namespace Suizhai.Capture;

public enum CaptureStatus { Success, NoSelection, NotText, Elevated, ClipboardBusy, Timeout, OwnWindow, Failed }

public sealed class CaptureResult
{
    public CaptureStatus Status { get; init; }
    public string Text { get; init; } = "";
    public string Method { get; init; } = "";
    public string Url { get; init; } = "";
    public required SourceWindow Source { get; init; }

    /// <summary>剪贴板恢复情况等附加说明，没有则为空。</summary>
    public string Note { get; init; } = "";

    /// <summary>替换默认的状态说明（例如截图识字没有识别到文字）。</summary>
    public string? MessageOverride { get; init; }

    /// <summary>截图识字时框选的图片：确认窗口里可以勾选"同时保存这张图片"。</summary>
    public System.Windows.Media.Imaging.BitmapSource? Image { get; init; }

    public string Message => MessageOverride ?? Status switch
    {
        CaptureStatus.Success => "",
        CaptureStatus.NoSelection => "没有读取到选中的文字。可以手动粘贴或直接输入。",
        CaptureStatus.NotText => "复制到的内容不是文字（可能是图片或文件）。",
        CaptureStatus.Elevated => "目标窗口以管理员身份运行，普通权限的随摘无法读取。可以手动复制后粘贴，或以管理员身份运行随摘。",
        CaptureStatus.ClipboardBusy => "剪贴板正被其他程序占用，为避免覆盖原内容已停止复制。可以手动复制后粘贴。",
        CaptureStatus.Timeout => "读取超时，目标程序可能没有响应。可以手动复制后粘贴。",
        CaptureStatus.OwnWindow => "",
        _ => "提取失败。可以手动复制后粘贴。",
    };
}

/// <summary>
/// 提取链路：管理员窗口检查 → UI Automation 读选区 → 后备复制（等按键松开、发送复制、
/// 用序列号确认剪贴板确实更新、恢复原剪贴板）。浏览器优先走复制，因为文字更完整，还能带出网页地址。
/// </summary>
public sealed class CaptureService(DiagnosticLog log) : IDisposable
{
    const int UiaTimeoutMs = 500;
    const int ReleaseTimeoutMs = 1000;
    const int CopyTimeoutMs = 800;
    const int WorkerTimeoutMs = 4000;

    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge", "chrome", "firefox", "brave", "vivaldi", "opera", "arc", "zen", "360se", "360chrome", "qqbrowser", "sogouexplorer", "2345explorer",
    };

    static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal", "OpenConsole", "conhost", "cmd", "powershell", "pwsh", "wezterm-gui", "alacritty", "mintty", "Tabby",
    };

    readonly UiaClient _uia = new(log);
    CaptureWorker? _worker;

    /// <summary>程序启动时预先拉起 UIA 辅助进程。</summary>
    public void WarmUp() => _uia.WarmUp();

    /// <summary>只用 UIA 读选区（优先焦点控件，必要时回退到鼠标点所在控件），不发送按键、不碰剪贴板。读不到返回 null。</summary>
    public Task<string?> ReadSelectionAsync(int timeoutMs, int? x = null, int? y = null) => _uia.RequestAsync("sel", 0, timeoutMs, x, y);

    /// <param name="knownSelection">划词工具条已经预读到的选区。非浏览器时直接使用，省去复制剪贴板。</param>
    public async Task<CaptureResult> CaptureAsync(SourceWindow source, IReadOnlyList<int> heldKeys, string? knownSelection = null)
    {
        var sw = Stopwatch.StartNew();
        var result = !string.IsNullOrWhiteSpace(knownSelection) && !Browsers.Contains(source.ProcessName) && !source.IsOwnProcess
            ? new CaptureResult { Status = CaptureStatus.Success, Text = knownSelection, Method = "uia-prefetch", Source = source }
            : await CaptureCoreAsync(source, heldKeys);
        log.Capture(source.ProcessName, result.Method == "" ? "none" : result.Method,
            result.Status + (result.Note == "" ? "" : "+clipboard-note"), sw.ElapsedMilliseconds);
        return result;
    }

    async Task<CaptureResult> CaptureCoreAsync(SourceWindow source, IReadOnlyList<int> heldKeys)
    {
        if (source.Hwnd == IntPtr.Zero || source.IsOwnProcess)
            return new CaptureResult { Status = CaptureStatus.OwnWindow, Source = source };

        // 普通权限进程无法向管理员窗口发送按键（UIPI），也读不到它的 UIA
        if (!Environment.IsPrivilegedProcess && ProcessInfo.IsElevated(source.ProcessId) == true)
            return new CaptureResult { Status = CaptureStatus.Elevated, Source = source };

        var isBrowser = Browsers.Contains(source.ProcessName);

        if (!isBrowser)
        {
            var text = await _uia.RequestAsync("sel", 0, UiaTimeoutMs);
            if (!string.IsNullOrWhiteSpace(text))
                return new CaptureResult { Status = CaptureStatus.Success, Text = text, Method = "uia", Source = source };
        }

        var copy = await CopyWithWorkerAsync(heldKeys, Terminals.Contains(source.ProcessName));
        var url = copy.Url ?? "";

        if (isBrowser && copy.Status is CaptureStatus.NoSelection or CaptureStatus.Timeout)
        {
            var text = await _uia.RequestAsync("sel", 0, UiaTimeoutMs);
            if (!string.IsNullOrWhiteSpace(text))
                copy = copy with { Status = CaptureStatus.Success, Text = text, Method = "uia" };
        }

        if (isBrowser && url == "")
            url = await _uia.RequestAsync("url", source.Hwnd.ToInt64(), 800) ?? "";

        return new CaptureResult
        {
            Status = copy.Status,
            Text = copy.Text ?? "",
            Method = copy.Method,
            Url = url,
            Note = copy.Note,
            Source = source,
        };
    }

    sealed record CopyOutcome(CaptureStatus Status, string? Text = null, string? Url = null, string Method = "clipboard", string Note = "");

    async Task<CopyOutcome> CopyWithWorkerAsync(IReadOnlyList<int> heldKeys, bool useCtrlInsert)
    {
        _worker ??= new CaptureWorker();
        var worker = _worker;
        using var cts = new CancellationTokenSource();
        var task = worker.RunAsync(() => CopySelectionAsync(worker.Owner, heldKeys, useCtrlInsert, cts.Token));
        if (await Task.WhenAny(task, Task.Delay(WorkerTimeoutMs)) == task)
        {
            try { return await task; }
            catch (Exception ex)
            {
                log.Event("capture-error", ex.GetType().Name);
                return new CopyOutcome(CaptureStatus.Failed);
            }
        }
        // worker 超时：先取消以阻止事后回写用户剪贴板，观察其异常，再丢弃重建
        cts.Cancel();
        _ = task.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        log.Event("capture-error", "worker timeout");
        _worker = null;
        worker.Dispose();
        return new CopyOutcome(CaptureStatus.Timeout);
    }

    static async Task<CopyOutcome> CopySelectionAsync(IntPtr owner, IReadOnlyList<int> heldKeys, bool useCtrlInsert, CancellationToken ct)
    {
        var snapshot = await ClipboardAccess.TakeSnapshotAsync(owner);
        if (snapshot is null) return new CopyOutcome(CaptureStatus.ClipboardBusy);
        if (ct.IsCancellationRequested) return new CopyOutcome(CaptureStatus.Timeout);

        if (!await KeyboardInput.WaitForReleaseAsync(heldKeys, ReleaseTimeoutMs))
            KeyboardInput.ForceRelease(heldKeys);
        if (ct.IsCancellationRequested) return new CopyOutcome(CaptureStatus.Timeout);

        var before = ClipboardAccess.SequenceNumber;
        if (!KeyboardInput.SendCopy(useCtrlInsert)) return new CopyOutcome(CaptureStatus.Failed);

        // 序列号没变说明目标程序没有写剪贴板：无选区或不支持复制。绝不使用旧内容。
        var sw = Stopwatch.StartNew();
        while (ClipboardAccess.SequenceNumber == before)
        {
            if (ct.IsCancellationRequested) return new CopyOutcome(CaptureStatus.Timeout);
            if (sw.ElapsedMilliseconds > CopyTimeoutMs) return new CopyOutcome(CaptureStatus.NoSelection);
            await Task.Delay(15);
        }

        // 有的程序先清空再分几次写入，文字可能稍晚才到
        string? text = null, url = null;
        var hasData = false;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (ct.IsCancellationRequested) return new CopyOutcome(CaptureStatus.Timeout);
            await Task.Delay(attempt == 0 ? 30 : 50);
            (text, url, hasData) = await ClipboardAccess.ReadTextAsync(owner);
            if (!string.IsNullOrEmpty(text)) break;
        }
        if (ct.IsCancellationRequested) return new CopyOutcome(CaptureStatus.Timeout);
        var afterRead = ClipboardAccess.SequenceNumber;

        var note = await RestoreAsync(owner, snapshot, afterRead);

        if (string.IsNullOrWhiteSpace(text))
            return new CopyOutcome(hasData ? CaptureStatus.NotText : CaptureStatus.NoSelection, Note: note);
        return new CopyOutcome(CaptureStatus.Success, text, url, Note: note);
    }

    static async Task<string> RestoreAsync(IntPtr owner, ClipboardSnapshot snapshot, uint expectedSequence)
    {
        // 读取之后又有别的程序写了剪贴板，就不要覆盖它
        if (ClipboardAccess.SequenceNumber != expectedSequence)
            return "剪贴板在提取期间被其他程序更新，未恢复原内容。";
        if (!snapshot.WasEmpty && snapshot.Items.Count == 0)
            return "原剪贴板内容的格式无法恢复，剪贴板中现在是刚复制的文字。";
        var restored = await ClipboardAccess.RestoreAsync(owner, snapshot, expectedSequence);
        if (restored is null)
            return "剪贴板在提取期间被其他程序更新，未恢复原内容。";
        if (restored == false)
            return "原剪贴板内容未能完整恢复。";
        if (snapshot.SkippedFormats > 0)
            return "剪贴板中的部分程序私有格式未能保留，文字等常见格式已恢复。";
        return "";
    }

    public void Dispose()
    {
        _worker?.Dispose();
        _uia.Dispose();
    }
}
