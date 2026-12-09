using System.Windows.Interop;
using System.Windows.Threading;

namespace Suizhai.Capture;

/// <summary>
/// 独立的 STA 线程，带自己的消息循环和一个仅消息窗口，作为剪贴板操作的所有者。
/// 剪贴板读取可能要等其他程序"延迟渲染"，放在这里不会拖住界面；
/// 如果卡死，主线程超时后丢弃这个 worker，下次新建一个。
/// </summary>
internal sealed class CaptureWorker : IDisposable
{
    readonly Thread _thread;
    Dispatcher? _dispatcher;
    HwndSource? _window;

    public IntPtr Owner => _window!.Handle;

    public CaptureWorker()
    {
        using var ready = new ManualResetEventSlim();
        Exception? initError = null;
        _thread = new Thread(() =>
        {
            try
            {
                _dispatcher = Dispatcher.CurrentDispatcher;
                _window = new HwndSource(new HwndSourceParameters("SuizhaiClipboard") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
            }
            catch (Exception ex)
            {
                initError = ex;
                return;
            }
            finally
            {
                ready.Set();
            }
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Suizhai Capture" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
        if (initError is not null) throw new InvalidOperationException("无法启动剪贴板工作线程。", initError);
    }

    public Task<T> RunAsync<T>(Func<Task<T>> work) => _dispatcher!.InvokeAsync(work).Task.Unwrap();

    public void Dispose()
    {
        if (_dispatcher is null || _dispatcher.HasShutdownStarted) return;
        _dispatcher.BeginInvoke(() =>
        {
            _window?.Dispose();
            _dispatcher.InvokeShutdown();
        });
    }
}
