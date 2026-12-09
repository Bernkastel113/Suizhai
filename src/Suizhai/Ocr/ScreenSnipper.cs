using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Suizhai.Ui;
using static Suizhai.Native.NativeMethods;
using Forms = System.Windows.Forms;

namespace Suizhai.Ocr;

/// <summary>截一次全屏，在每块显示器上铺一层框选窗口，等用户框出区域。</summary>
internal static class ScreenSnipper
{
    /// <summary>框好的区域：截图、它在屏幕上的中心点（物理像素，用来判断来自哪个窗口）。</summary>
    public sealed record Snip(BitmapSource Image, POINT Center);

    public static Task<Snip?> SelectAsync()
    {
        var done = new TaskCompletionSource<Snip?>();
        var windows = new List<ScreenSnipWindow>();

        var closing = false;
        void Finish(Snip? snip)
        {
            if (closing || done.Task.IsCompleted) return;
            closing = true;
            foreach (var w in windows.ToList())
            {
                try { if (w.IsLoaded) w.Close(); }
                catch (InvalidOperationException) { }
            }
            done.TrySetResult(snip);
        }

        foreach (var screen in Forms.Screen.AllScreens)
        {
            var b = screen.Bounds;
            var bounds = new RECT { Left = b.Left, Top = b.Top, Right = b.Right, Bottom = b.Bottom };
            var image = CaptureScreen(bounds);
            if (image is null) continue;
            var window = new ScreenSnipWindow(image, bounds);
            window.Selected += (w, px) =>
            {
                var crop = new CroppedBitmap(w.Image, px);
                crop.Freeze();
                var center = new POINT { X = w.Bounds.Left + px.X + px.Width / 2, Y = w.Bounds.Top + px.Y + px.Height / 2 };
                Finish(new Snip(crop, center));
            };
            window.Cancelled += () => Finish(null);
            // 兜底处理 Alt+F4 或外部关闭框选窗，防止 TaskCompletionSource 永不完成导致 OCR 与划词工具条永久锁死
            window.Closed += (_, _) => Finish(null);
            window.Deactivated += (_, _) =>
                // 切到了随摘以外的程序（例如按了 Alt+Tab）就取消；在两块屏幕的框选层之间切换不算。
                // 激活切换的瞬间前台窗口可能还没定下来，稍等一下再判断
                window.Dispatcher.BeginInvoke(() =>
                {
                    var fg = GetForegroundWindow();
                    if (fg == IntPtr.Zero) return;
                    GetWindowThreadProcessId(fg, out var pid);
                    if (pid != Environment.ProcessId) Finish(null);
                }, System.Windows.Threading.DispatcherPriority.Background);
            windows.Add(window);
        }

        if (windows.Count == 0) return Task.FromResult<Snip?>(null);
        foreach (var w in windows) w.Show();

        // 让鼠标所在那块屏幕的框选层拿到键盘焦点（Esc）
        GetCursorPos(out var cursor);
        var active = windows.FirstOrDefault(w => cursor.X >= w.Bounds.Left && cursor.X < w.Bounds.Right &&
                                                 cursor.Y >= w.Bounds.Top && cursor.Y < w.Bounds.Bottom) ?? windows[0];
        WindowHelper.ForceForeground(active);
        active.Focus();
        return done.Task;
    }

    /// <summary>截取一块显示器的画面（物理像素）。</summary>
    static BitmapSource? CaptureScreen(RECT bounds)
    {
        int w = bounds.Right - bounds.Left, h = bounds.Bottom - bounds.Top;
        if (w <= 0 || h <= 0) return null;
        using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
            g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, new System.Drawing.Size(w, h),
                System.Drawing.CopyPixelOperation.SourceCopy | System.Drawing.CopyPixelOperation.CaptureBlt);
        var hbitmap = bmp.GetHbitmap();
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(hbitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            DeleteObject(hbitmap);
        }
    }
}
