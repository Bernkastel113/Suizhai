namespace Suizhai.Startup;

/// <summary>
/// 单实例：第一个启动的进程持有互斥量；之后再启动的进程通过命名事件通知它（打开摘录库），然后自己退出。
/// </summary>
internal sealed class SingleInstance : IDisposable
{
#if DEBUG
    // 调试版和正在使用的正式版互不干扰
    const string MutexName = @"Local\Suizhai.Debug.SingleInstance";
    const string ActivateEventName = @"Local\Suizhai.Debug.Activate";
#elif PERF
    // 性能回归用的正式版：同样不能去唤醒正在使用的随摘
    const string MutexName = @"Local\Suizhai.Perf.SingleInstance";
    const string ActivateEventName = @"Local\Suizhai.Perf.Activate";
#else
    const string MutexName = @"Local\Suizhai.SingleInstance";
    const string ActivateEventName = @"Local\Suizhai.Activate";
#endif

    readonly Mutex _mutex;
    readonly string _activateEventName;
    EventWaitHandle? _activateEvent;
    RegisteredWaitHandle? _activateWait;

    SingleInstance(Mutex mutex, string activateEventName) => (_mutex, _activateEventName) = (mutex, activateEventName);

    /// <summary>成为唯一实例时返回对象；已有实例在运行时通知它，返回 null。</summary>
    public static SingleInstance? TryAcquire() => TryAcquire(MutexName, ActivateEventName);

    /// <summary>
    /// 更新重启专用：先等待旧版本进程完全退出并释放单实例锁，避免新实例误把旧实例当成重复启动而直接退出。
    /// </summary>
    public static SingleInstance? TryAcquireAfterWait(int waitPid, int waitProcessMs = 15_000, int acquireRetryMs = 3_000)
    {
        if (waitPid > 0 && waitPid != Environment.ProcessId)
        {
            try
            {
                using var previous = System.Diagnostics.Process.GetProcessById(waitPid);
                previous.WaitForExit(waitProcessMs);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }

        var deadline = Environment.TickCount64 + acquireRetryMs;
        while (true)
        {
            var mutex = new Mutex(true, MutexName, out var isFirst);
            if (isFirst) return new SingleInstance(mutex, ActivateEventName);
            mutex.Dispose();
            if (Environment.TickCount64 >= deadline) break;
            Thread.Sleep(100);
        }
        return TryAcquire();
    }

#if DEBUG
    /// <summary>同一个样例库只开一扇预览窗口，不同数据目录的预览可以并行。</summary>
    public static SingleInstance? TryAcquirePreview(string dataDirectory)
    {
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory)).ToUpperInvariant();
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(directory)));
        return TryAcquire($"{MutexName}.Preview.{key}", $"{ActivateEventName}.Preview.{key}");
    }
#endif

    static SingleInstance? TryAcquire(string mutexName, string activateEventName)
    {
        var mutex = new Mutex(true, mutexName, out var isFirst);
        if (isFirst) return new SingleInstance(mutex, activateEventName);
        mutex.Dispose();
        if (EventWaitHandle.TryOpenExisting(activateEventName, out var activate))
        {
            using (activate) activate.Set();
        }
        return null;
    }

    /// <summary>程序准备好之后再开始接收其他进程的通知。回调在线程池线程上执行。</summary>
    public void ListenForActivation(Action onActivate)
    {
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, _activateEventName);
        _activateWait = ThreadPool.RegisterWaitForSingleObject(_activateEvent, (_, _) => onActivate(), null, Timeout.Infinite, false);
    }

    public void Dispose()
    {
        _activateWait?.Unregister(null);
        _activateEvent?.Dispose();
        _mutex.Dispose();
    }
}
