using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using Suizhai.Core;

namespace Suizhai.Ui;

internal sealed record DroppedPiece(string Title, string Text, string Method, string? ImagePath = null);

/// <summary>
/// 拖进摘录库窗口的东西：文本文件（txt、md 等）读成文字，图片保留原图并自动尝试识字，网页、文档里拖出来的文字直接用。
/// </summary>
internal static class DroppedContent
{
    static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".md", ".markdown", ".text", ".csv", ".log", ".json", ".xml", ".html", ".htm", ".srt", ".ini" };

    static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff" };

    /// <summary>能不能处理（拖动经过时决定显示"可以放下"还是"禁止"）。</summary>
    public static bool CanAccept(IDataObject data) =>
        data.GetData(DataFormats.FileDrop) is string[] files
            ? files.Any(f => TextExtensions.Contains(Path.GetExtension(f)) || ImageExtensions.Contains(Path.GetExtension(f)))
            : data.GetDataPresent(DataFormats.UnicodeText);

    /// <summary>读出每一段文字（标题、正文、提取方式、可选原图路径）和没能读的文件（原因）。图片识别在后台做，无文字时仍保留原图。</summary>
    public static async Task<(List<DroppedPiece> Pieces, List<string> Skipped)> ReadAsync(IDataObject data, bool tidyOcr)
    {
        var pieces = new List<DroppedPiece>();
        var skipped = new List<string>();
        if (data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var file in files.Take(50))
            {
                var name = Path.GetFileName(file);
                var ext = Path.GetExtension(file);
                try
                {
                    if (Directory.Exists(file)) { skipped.Add($"{name}：是文件夹"); continue; }
                    if (TextExtensions.Contains(ext))
                    {
                        if (new FileInfo(file).Length > 4 * 1024 * 1024) { skipped.Add($"{name}：文件太大"); continue; }
                        var text = TextUtil.NormalizeNewlines(ReadText(await File.ReadAllBytesAsync(file))).Trim();
                        pieces.Add(new(Path.GetFileNameWithoutExtension(file), text, "file"));
                    }
                    else if (ImageExtensions.Contains(ext))
                    {
                        if (new FileInfo(file).Length > 20 * 1024 * 1024) { skipped.Add($"{name}：图片太大（超过 20 MB）"); continue; }
                        var image = new BitmapImage();
                        image.BeginInit();
                        image.CacheOption = BitmapCacheOption.OnLoad;
                        image.UriSource = new Uri(file);
                        image.EndInit();
                        image.Freeze();
                        var ocr = await Ocr.OcrService.RecognizeAsync(image);
                        var text = ocr.Error is null ? (tidyOcr ? TextTidy.Tidy(ocr.Text) : ocr.Text).Trim() : "";
                        pieces.Add(new(Path.GetFileNameWithoutExtension(file), text, "ocr+file", file));
                    }
                    else skipped.Add($"{name}：不支持这种文件");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    skipped.Add($"{name}：{ex.Message}");
                }
            }
            if (files.Length > 50) skipped.Add($"一次最多导入 50 个文件，其余 {files.Length - 50} 个没有处理");
        }
        else if (data.GetData(DataFormats.UnicodeText) is string dropped && dropped.Trim().Length > 0)
        {
            pieces.Add(new("", TextUtil.NormalizeNewlines(dropped).Trim(), "drop-text"));
        }
        return (pieces, skipped);
    }

    /// <summary>有 BOM 按 BOM；否则先按 UTF-8，不是合法的 UTF-8 就按 GB18030（中文 Windows 记事本以前的默认编码）。</summary>
    static string ReadText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(54936).GetString(bytes);
        }
    }
}
