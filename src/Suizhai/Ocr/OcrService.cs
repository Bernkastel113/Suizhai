using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media.Imaging;
using Suizhai.Core.Ocr;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Suizhai.Ocr;

/// <summary>调用 Windows 自带的离线文字识别（Windows.Media.Ocr），不联网。</summary>
internal static class OcrService
{
    public sealed record Result(string Text, string Language, string? Error);

    /// <summary>
    /// 选识别语言：先按用户的系统语言；不行就优先简体中文（中文引擎也能认英文），再退到任意已安装的语言。
    /// 一个识别语言都没装时返回 null。
    /// </summary>
    static OcrEngine? CreateEngine()
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is not null) return engine;
        var langs = OcrEngine.AvailableRecognizerLanguages;
        var pick = langs.FirstOrDefault(l => l.LanguageTag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase))
                   ?? langs.FirstOrDefault(l => l.LanguageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                   ?? langs.FirstOrDefault();
        return pick is null ? null : OcrEngine.TryCreateFromLanguage(new Language(pick.LanguageTag));
    }

    public static async Task<Result> RecognizeAsync(BitmapSource image)
    {
        var engine = CreateEngine();
        if (engine is null)
            return new Result("", "", "系统里没有安装文字识别语言。请在“设置 → 时间和语言 → 语言和区域”中，打开中文的“语言选项”，安装“光学字符识别”。");

        var maxDim = OcrEngine.MaxImageDimension;
        var baseScale = Math.Min(1.0, Math.Min((double)maxDim / Math.Max(1, image.PixelWidth), (double)maxDim / Math.Max(1, image.PixelHeight)));

        // 首轮按不超引擎最大边长的原图识别；若首轮未认出字或字高 < 24px，按倍率放大后重试，仅当结果更优时采纳
        var result = await RecognizeScaledAsync(engine, image, baseScale);
        var text = OcrText.JoinLines(result.Lines.Select(line => line.Words.Select(w => w.Text)));
        var height = MedianWordHeight(result);
        if (height is > 0 and < 24 || string.IsNullOrWhiteSpace(text))
        {
            var desired = height is > 0 and < 24 ? Math.Clamp(40 / height, 1.5, 4.0) : 2.0;
            var maxAllowed = Math.Min((double)maxDim / Math.Max(1, image.PixelWidth), (double)maxDim / Math.Max(1, image.PixelHeight));
            var scale = Math.Min(desired, maxAllowed);
            if (scale > baseScale * 1.15)
            {
                var retry = await RecognizeScaledAsync(engine, image, scale);
                var retryText = OcrText.JoinLines(retry.Lines.Select(line => line.Words.Select(w => w.Text)));
                if (retryText.Length > 0 && (text.Length == 0 || retryText.Length >= text.Length * 4 / 5))
                    text = retryText;
            }
        }
        return new Result(text, engine.RecognizerLanguage.DisplayName, null);
    }

    static async Task<OcrResult> RecognizeScaledAsync(OcrEngine engine, BitmapSource image, double scale)
    {
        using var bitmap = await ToSoftwareBitmapAsync(Prepare(image, scale));
        return await engine.RecognizeAsync(bitmap);
    }

    /// <summary>
    /// 转成灰度（去掉 ClearType 文字边缘的彩色杂边），需要时用高质量插值缩放（支持放大与超大截图缩小）。
    /// </summary>
    static BitmapSource Prepare(BitmapSource image, double scale)
    {
        BitmapSource gray = new FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Gray8, null, 0);
        if (Math.Abs(scale - 1.0) <= 0.01) return gray;
        int w = Math.Max(1, (int)Math.Round(image.PixelWidth * scale));
        int h = Math.Max(1, (int)Math.Round(image.PixelHeight * scale));
        var visual = new System.Windows.Media.DrawingVisual();
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(visual, System.Windows.Media.BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
            dc.DrawImage(gray, new System.Windows.Rect(0, 0, w, h));
        var target = new RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        target.Render(visual);
        return target;
    }

    static double MedianWordHeight(OcrResult result)
    {
        var heights = result.Lines.SelectMany(l => l.Words).Select(w => w.BoundingRect.Height).Order().ToList();
        return heights.Count == 0 ? 0 : heights[heights.Count / 2];
    }

    static async Task<SoftwareBitmap> ToSoftwareBitmapAsync(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
        using var memory = new MemoryStream();
        encoder.Save(memory);
        memory.Position = 0;
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(memory.AsRandomAccessStream());
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
    }
}
