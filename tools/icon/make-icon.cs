#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property OutputType=Exe
#:property PublishAot=false
#:property PublishTrimmed=false
// 生成随摘图标：深墨绿圆角方块 + 米色纸页 + 一道琥珀色"划线"。
// 用法：dotnet run tools\icon\make-icon.cs -- <输出 .ico 路径> [预览 .png 路径]
// 大尺寸画出文字行，24px 及以下只保留纸页和划线，保证小图标也清楚。
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

var icoPath = args.Length > 0 ? args[0] : "app.ico";
var previewPath = args.Length > 1 ? args[1] : null;

int[] sizes = [16, 20, 24, 32, 40, 48, 64, 256];
var t = new Thread(() =>
{
    var frames = sizes.Select(s => (Size: s, Bitmap: Render(s))).ToList();
    WriteIco(icoPath, frames);
    if (previewPath is not null) WritePreview(previewPath);
    Console.WriteLine($"written {icoPath}");
});
t.SetApartmentState(ApartmentState.STA);
t.Start();
t.Join();

static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

static void Draw(DrawingContext dc, double size)
{
    var simple = size <= 24;
    dc.PushTransform(new ScaleTransform(size / 256.0, size / 256.0));

    // 底：深墨绿圆角方块，上浅下深
    var tile = new RectangleGeometry(new Rect(8, 8, 240, 240), 58, 58);
    var bg = new LinearGradientBrush(C("#2F6A58"), C("#173A31"), new Point(0.2, 0), new Point(0.8, 1));
    dc.DrawGeometry(bg, null, tile);

    // 纸页（略微右倾，像随手抽出的一张）
    dc.PushTransform(new RotateTransform(-6, 128, 132));
    var page = simple ? new Rect(66, 50, 124, 156) : new Rect(70, 50, 116, 152);
    dc.DrawRoundedRectangle(new SolidColorBrush(C("#000000")) { Opacity = 0.18 }, null,
        new Rect(page.X + 4, page.Y + 8, page.Width, page.Height), 16, 16);
    dc.DrawRoundedRectangle(new SolidColorBrush(C("#F7F2E6")), null, page, 16, 16);

    var ink = new SolidColorBrush(C("#9FB2AA"));
    if (!simple)
    {
        // 文字行
        dc.DrawRoundedRectangle(ink, null, new Rect(92, 82, 72, 10), 5, 5);
        dc.DrawRoundedRectangle(ink, null, new Rect(92, 148, 56, 10), 5, 5);
        dc.DrawRoundedRectangle(ink, null, new Rect(92, 172, 64, 10), 5, 5);
    }
    dc.Pop();

    // 琥珀色划线：横跨纸页并伸出右侧，表示"划一下就收下"
    var marker = new LinearGradientBrush(C("#F6C25B"), C("#E9993A"), new Point(0, 0), new Point(1, 0));
    dc.PushTransform(new RotateTransform(-6, 128, 132));
    if (simple)
        dc.DrawRoundedRectangle(marker, null, new Rect(56, 104, 168, 44), 22, 22);
    else
    {
        dc.DrawRoundedRectangle(marker, null, new Rect(80, 106, 140, 32), 16, 16);
        // 被划中的那一行字压在荧光笔上，读起来像"高亮的一句话"
        dc.DrawRoundedRectangle(new SolidColorBrush(C("#2C5446")), null, new Rect(92, 117, 80, 10), 5, 5);
    }
    dc.Pop();

    dc.Pop();
}

static BitmapSource Render(int size)
{
    var visual = new DrawingVisual();
    using (var dc = visual.RenderOpen()) Draw(dc, size);
    var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
    bmp.Render(visual);
    bmp.Freeze();
    return bmp;
}

static byte[] Png(BitmapSource bmp)
{
    var enc = new PngBitmapEncoder();
    enc.Frames.Add(BitmapFrame.Create(bmp));
    using var ms = new MemoryStream();
    enc.Save(ms);
    return ms.ToArray();
}

/// <summary>小尺寸存 32 位 DIB（兼容性最好），256 存 PNG。</summary>
static byte[] Dib(BitmapSource bmp)
{
    var s = bmp.PixelWidth;
    var converted = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
    var pixels = new byte[s * s * 4];
    converted.CopyPixels(pixels, s * 4, 0);
    using var ms = new MemoryStream();
    using var w = new BinaryWriter(ms);
    var maskStride = (s + 31) / 32 * 4;
    w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32); w.Write(0);
    w.Write(s * s * 4 + maskStride * s); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
    for (var y = s - 1; y >= 0; y--) w.Write(pixels, y * s * 4, s * 4);
    w.Write(new byte[maskStride * s]);
    return ms.ToArray();
}

static void WriteIco(string path, List<(int Size, BitmapSource Bitmap)> frames)
{
    var images = frames.Select(f => f.Size >= 256 ? Png(f.Bitmap) : Dib(f.Bitmap)).ToList();
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
    using var fs = File.Create(path);
    using var w = new BinaryWriter(fs);
    w.Write((short)0); w.Write((short)1); w.Write((short)frames.Count);
    var offset = 6 + 16 * frames.Count;
    for (var i = 0; i < frames.Count; i++)
    {
        var s = frames[i].Size;
        w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
        w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
        w.Write(images[i].Length); w.Write(offset);
        offset += images[i].Length;
    }
    foreach (var img in images) w.Write(img);
}

/// <summary>预览图：浅色和深色任务栏背景上，各尺寸按 1:1 和放大显示。</summary>
static void WritePreview(string path)
{
    int[] show = [256, 64, 48, 32, 24, 16];
    var visual = new DrawingVisual();
    using (var dc = visual.RenderOpen())
    {
        foreach (var (row, bgHex) in new[] { (0, "#F3F3F3"), (1, "#202020") })
        {
            dc.DrawRectangle(new SolidColorBrush(C(bgHex)), null, new Rect(0, row * 300, 760, 300));
            var x = 24.0;
            foreach (var s in show)
            {
                var img = Render(s);
                dc.DrawImage(img, new Rect(x, row * 300 + 22 + (256 - s) / 2.0, s, s));
                x += s + 28;
            }
        }
    }
    var bmp = new RenderTargetBitmap(760, 600, 96, 96, PixelFormats.Pbgra32);
    bmp.Render(visual);
    File.WriteAllBytes(path, Png(bmp));
}
