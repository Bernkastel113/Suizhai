using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using static Suizhai.Native.NativeMethods;

namespace Suizhai.Capture;

/// <summary>剪贴板的一份备份，只包含能安全复制的常见格式。</summary>
internal sealed class ClipboardSnapshot
{
    public List<(uint Format, byte[] Data)> Items { get; } = [];
    public bool WasEmpty { get; set; }

    /// <summary>剪贴板里有、但没有备份下来的格式数量（程序私有格式、GDI 句柄等）。</summary>
    public int SkippedFormats { get; set; }
}

/// <summary>
/// 直接调用 Win32 剪贴板接口。所有方法都在 CaptureWorker 线程上调用；
/// 打开剪贴板后不跨 await，保证同一段同步代码里打开并关闭。
/// </summary>
internal static partial class ClipboardAccess
{
    const long MaxFormatBytes = 64L * 1024 * 1024;

    static readonly uint CF_RTF = RegisterClipboardFormatW("Rich Text Format");
    static readonly uint CF_HTML = RegisterClipboardFormatW("HTML Format");
    static readonly uint CF_PNG = RegisterClipboardFormatW("PNG");
    static readonly uint CF_DROPEFFECT = RegisterClipboardFormatW("Preferred DropEffect");
    static readonly uint CF_EXCLUDE_MONITOR = RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing");
    static readonly uint CF_NO_HISTORY = RegisterClipboardFormatW("CanIncludeInClipboardHistory");
    static readonly uint CF_NO_CLOUD = RegisterClipboardFormatW("CanUploadToCloudClipboard");

    /// <summary>会备份并恢复的格式。都是 HGLOBAL 内存块，可以直接按字节复制。</summary>
    static readonly uint[] SavedFormats = [CF_UNICODETEXT, CF_LOCALE, CF_RTF, CF_HTML, CF_DIB, CF_PNG, CF_HDROP, CF_DROPEFFECT];

    /// <summary>系统会根据已备份格式自动合成的格式，不算丢失。</summary>
    static readonly uint[] SynthesizedFormats = [CF_TEXT, CF_OEMTEXT, CF_BITMAP, CF_DIBV5, CF_PALETTE];

    public static uint SequenceNumber => GetClipboardSequenceNumber();

    public static async Task<bool> OpenAsync(IntPtr owner, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (!OpenClipboard(owner))
        {
            if (sw.ElapsedMilliseconds > timeoutMs) return false;
            await Task.Delay(15);
        }
        return true;
    }

    public static async Task<ClipboardSnapshot?> TakeSnapshotAsync(IntPtr owner)
    {
        if (!await OpenAsync(owner, 500)) return null;
        try
        {
            var snapshot = new ClipboardSnapshot { WasEmpty = CountClipboardFormats() == 0 };
            for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f))
            {
                if (SynthesizedFormats.Contains(f)) continue;
                if (!SavedFormats.Contains(f)) { snapshot.SkippedFormats++; continue; }
                var data = ReadBytes(f);
                if (data is null) snapshot.SkippedFormats++;
                else snapshot.Items.Add((f, data));
            }
            return snapshot;
        }
        finally { CloseClipboard(); }
    }

    /// <summary>把备份写回剪贴板，并标记不进入剪贴板历史、不上传云剪贴板。返回是否成功写入；若期间剪贴板已被改动返回 null。</summary>
    public static async Task<bool?> RestoreAsync(IntPtr owner, ClipboardSnapshot snapshot, uint? expectedSequence = null)
    {
        if (!await OpenAsync(owner, 500)) return false;
        try
        {
            // 在持有 OpenClipboard 后、EmptyClipboard 前再次校验序列号，消除 TOCTOU 竞态覆盖用户新复制内容
            if (expectedSequence is { } seq && SequenceNumber != seq) return null;
            if (!EmptyClipboard()) return false;
            if (snapshot.WasEmpty) return true;
            var ok = true;
            foreach (var (format, data) in snapshot.Items) ok &= SetBytes(format, data);
            SetBytes(CF_EXCLUDE_MONITOR, [0, 0, 0, 0]);
            SetBytes(CF_NO_HISTORY, BitConverter.GetBytes(0));
            SetBytes(CF_NO_CLOUD, BitConverter.GetBytes(0));
            return ok;
        }
        finally { CloseClipboard(); }
    }

    /// <summary>读取当前剪贴板的文字和网页来源地址（浏览器复制时 HTML 格式里带 SourceURL）。</summary>
    public static async Task<(string? Text, string? SourceUrl, bool HasAnyData)> ReadTextAsync(IntPtr owner)
    {
        if (!await OpenAsync(owner, 300)) return (null, null, false);
        try
        {
            var hasData = CountClipboardFormats() > 0;
            string? text = null;
            if (IsClipboardFormatAvailable(CF_UNICODETEXT) && ReadBytes(CF_UNICODETEXT) is { } bytes)
            {
                text = Encoding.Unicode.GetString(bytes);
                var nul = text.IndexOf('\0');
                if (nul >= 0) text = text[..nul];
            }
            string? url = null;
            if (IsClipboardFormatAvailable(CF_HTML) && ReadBytes(CF_HTML) is { } html)
                url = ParseHtmlSourceUrl(html);
            return (text, url, hasData);
        }
        finally { CloseClipboard(); }
    }

    static string? ParseHtmlSourceUrl(byte[] html)
    {
        var header = Encoding.UTF8.GetString(html, 0, Math.Min(html.Length, 4096));
        var htmlStart = header.IndexOf('<');
        if (htmlStart >= 0) header = header[..htmlStart];
        var m = SourceUrlRegex().Match(header);
        if (!m.Success) return null;
        var url = m.Groups[1].Value.Trim();
        return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? url : null;
    }

    [GeneratedRegex(@"^SourceURL:(.+?)\r?$", RegexOptions.Multiline)]
    private static partial Regex SourceUrlRegex();

    static byte[]? ReadBytes(uint format)
    {
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;
        var size = (long)GlobalSize(handle);
        if (size <= 0 || size > MaxFormatBytes) return null;
        var ptr = GlobalLock(handle);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            var data = new byte[size];
            Marshal.Copy(ptr, data, 0, (int)size);
            return data;
        }
        finally { GlobalUnlock(handle); }
    }

    static bool SetBytes(uint format, byte[] data)
    {
        var mem = GlobalAlloc(GMEM_MOVEABLE, (nuint)data.Length);
        if (mem == IntPtr.Zero) return false;
        var ptr = GlobalLock(mem);
        if (ptr == IntPtr.Zero) { GlobalFree(mem); return false; }
        Marshal.Copy(data, 0, ptr, data.Length);
        GlobalUnlock(mem);
        if (SetClipboardData(format, mem) != IntPtr.Zero) return true;
        GlobalFree(mem);
        return false;
    }
}
