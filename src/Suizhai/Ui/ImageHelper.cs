using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using Suizhai.Core.Storage;

namespace Suizhai.Ui;

/// <summary>图片附件的界面部分：编码成 PNG 存进附件文件夹、读缩略图（缓存）、剪贴板里的图片。</summary>
internal static class ImageHelper
{
    public static byte[] EncodePng(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>截图、剪贴板里的图片存成 PNG 附件文件。</summary>
    public static AttachmentFile Save(AttachmentStore store, BitmapSource image) =>
        store.Save(EncodePng(image), "png", image.PixelWidth, image.PixelHeight);

    /// <summary>剪贴板里的图片（截图软件、浏览器"复制图片"）；没有或读不出来返回 null。</summary>
    public static BitmapSource? ClipboardImage()
    {
        try
        {
            if (!Clipboard.ContainsImage()) return null;
            var image = Clipboard.GetImage();
            if (image is null) return null;
            // 剪贴板里的位图可能带着透明通道全为 0 的问题（某些程序），统一转成不带透明通道的 Bgr32 再存
            var converted = new FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Bgr32, null, 0);
            converted.Freeze();
            return converted;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or OutOfMemoryException or InvalidOperationException)
        {
            return null;
        }
    }

    const int MaxCacheEntries = 256;
    static readonly object CacheGate = new();
    static readonly Dictionary<string, LinkedListNode<(string Key, BitmapImage Image)>> CacheMap = new(StringComparer.OrdinalIgnoreCase);
    static readonly LinkedList<(string Key, BitmapImage Image)> CacheLru = new();

    /// <summary>清空缩略图缓存（从备份恢复后调用，避免继续显示旧文件缓存）。</summary>
    public static void ClearCache()
    {
        lock (CacheGate)
        {
            CacheMap.Clear();
            CacheLru.Clear();
        }
    }

    /// <summary>读一张图（按宽度缩小解码，列表缩略图用），读完关闭文件，不锁住它。读不了返回 null。</summary>
    public static BitmapImage? Load(string path, int decodeWidth = 0)
    {
        var key = $"{path}|{decodeWidth}";
        if (decodeWidth > 0)
        {
            lock (CacheGate)
            {
                if (CacheMap.TryGetValue(key, out var node))
                {
                    CacheLru.Remove(node);
                    CacheLru.AddFirst(node);
                    return node.Value.Image;
                }
            }
        }
        if (!File.Exists(path)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.UriSource = new Uri(path);
            if (decodeWidth > 0) image.DecodePixelWidth = decodeWidth;
            image.EndInit();
            image.Freeze();
            // 缩略图用有界 LRU 缓存（大图看完就丢），避免长时间滚动占用过多内存
            if (decodeWidth > 0)
            {
                lock (CacheGate)
                {
                    if (CacheMap.TryGetValue(key, out var existing))
                    {
                        CacheLru.Remove(existing);
                        existing.Value = (key, image);
                        CacheLru.AddFirst(existing);
                    }
                    else
                    {
                        var node = CacheLru.AddFirst((key, image));
                        CacheMap[key] = node;
                        while (CacheMap.Count > MaxCacheEntries && CacheLru.Last is { } tail)
                        {
                            CacheLru.RemoveLast();
                            CacheMap.Remove(tail.Value.Key);
                        }
                    }
                }
            }
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>附件文件名 → 缩略图（ConverterParameter 是解码宽度，默认 96）。附件文件夹由 App 设置。</summary>
public sealed class ThumbnailConverter : IValueConverter
{
    public static string? Folder { get; set; }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string name || name.Length == 0 || Folder is null) return null;
        var width = int.TryParse(parameter as string, out var w) ? w : 96;
        return ImageHelper.Load(Path.Combine(Folder, name), width);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
