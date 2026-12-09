using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static Suizhai.Native.NativeMethods;

namespace Suizhai.Ocr;

/// <summary>
/// 一块显示器上的框选层：铺满整块屏幕，显示按下快捷键那一刻的画面，拖动鼠标框出要识别的区域。
/// 每块显示器一个窗口，这样不同缩放比例的显示器都能按自己的像素精确对齐。
/// </summary>
internal partial class ScreenSnipWindow : Window
{
    readonly BitmapSource _image;
    readonly RECT _bounds;
    Point? _start;

    /// <summary>选好了：参数是在这块屏幕截图里的像素区域。</summary>
    public event Action<ScreenSnipWindow, Int32Rect>? Selected;
    public event Action? Cancelled;

    public BitmapSource Image => _image;
    public RECT Bounds => _bounds;

    public ScreenSnipWindow(BitmapSource image, RECT bounds)
    {
        _image = image;
        _bounds = bounds;
        InitializeComponent();
        Shot.Source = image;
        SourceInitialized += (_, _) => PlaceOnMonitor();
        // 移到另一块缩放比例不同的显示器时，WPF 会按新比例改窗口大小，显示后再精确对齐一次
        Loaded += (_, _) => { PlaceOnMonitor(); UpdateDim(null); };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(PlaceOnMonitor, System.Windows.Threading.DispatcherPriority.Loaded);
        ContentRendered += (_, _) => PlaceOnMonitor();
        SizeChanged += (_, _) => UpdateDim(CurrentRect());
    }

    void PlaceOnMonitor()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        SetWindowPos(hwnd, IntPtr.Zero, _bounds.Left, _bounds.Top, _bounds.Right - _bounds.Left, _bounds.Bottom - _bounds.Top,
            SWP_NOZORDER | SWP_NOACTIVATE);
    }

    Rect? CurrentRect()
    {
        if (_start is not { } s || Selection.Visibility != Visibility.Visible) return null;
        return new Rect(Canvas.GetLeft(Selection), Canvas.GetTop(Selection), Selection.Width, Selection.Height);
    }

    void UpdateDim(Rect? selection)
    {
        var full = new RectangleGeometry(new Rect(0, 0, Math.Max(1, ActualWidth), Math.Max(1, ActualHeight)));
        Dim.Data = selection is { } r
            ? new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(r))
            : full;
    }

    void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _start = e.GetPosition(Root);
        CaptureMouse();
        Hint.Visibility = Visibility.Collapsed;
        Update(_start.Value);
    }

    void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_start is null || e.LeftButton != MouseButtonState.Pressed) return;
        Update(e.GetPosition(Root));
    }

    void Update(Point current)
    {
        var s = _start!.Value;
        var r = new Rect(s, current);
        Canvas.SetLeft(Selection, r.X);
        Canvas.SetTop(Selection, r.Y);
        Selection.Width = r.Width;
        Selection.Height = r.Height;
        Selection.Visibility = Visibility.Visible;
        UpdateDim(r);

        var px = ToPixels(r);
        SizeText.Text = $"{px.Width} × {px.Height}";
        SizeTag.Visibility = Visibility.Visible;
        var tagWidth = SizeTag.ActualWidth > 0 ? SizeTag.ActualWidth : 88;
        Canvas.SetLeft(SizeTag, Math.Clamp(r.X, 0, Math.Max(0, ActualWidth - tagWidth - 4)));
        Canvas.SetTop(SizeTag, r.Y >= 28 ? r.Y - 26 : Math.Min(Math.Max(0, ActualHeight - 26), r.Bottom + 4));
    }

    /// <summary>窗口坐标（WPF 单位）换算成截图像素。</summary>
    Int32Rect ToPixels(Rect r)
    {
        double sx = _image.PixelWidth / Math.Max(1, ActualWidth), sy = _image.PixelHeight / Math.Max(1, ActualHeight);
        var x = (int)Math.Round(Math.Clamp(r.X * sx, 0, _image.PixelWidth));
        var y = (int)Math.Round(Math.Clamp(r.Y * sy, 0, _image.PixelHeight));
        var right = (int)Math.Round(Math.Clamp(r.Right * sx, 0, _image.PixelWidth));
        var bottom = (int)Math.Round(Math.Clamp(r.Bottom * sy, 0, _image.PixelHeight));
        return new Int32Rect(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y));
    }

    void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_start is null) return;
        ReleaseMouseCapture();
        var px = ToPixels(new Rect(_start.Value, e.GetPosition(Root)));
        _start = null;
        // 只是点了一下：清掉选区，可以重新框
        if (px.Width < 8 || px.Height < 8)
        {
            Selection.Visibility = Visibility.Collapsed;
            SizeTag.Visibility = Visibility.Collapsed;
            UpdateDim(null);
            return;
        }
        Selected?.Invoke(this, px);
    }

    void OnRightUp(object sender, MouseButtonEventArgs e) => Cancelled?.Invoke();

#if DEBUG
    /// <summary>调试截图用：不动鼠标，直接画出一个选区。</summary>
    public void DebugShowSelection(Rect r)
    {
        _start = r.TopLeft;
        Hint.Visibility = Visibility.Collapsed;
        Update(r.BottomRight);
    }
#endif

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Cancelled?.Invoke();
    }
}
