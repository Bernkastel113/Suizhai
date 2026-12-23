using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Suizhai.Core.Diagnostics;
using Suizhai.Native;

namespace Suizhai.Capture;

/// <summary>
/// 主进程一侧：管理常驻的 UIA 辅助进程并发送请求。
/// 绑定 Windows Job Object（主进程退出时系统自动清理子进程），请求超时或辅助进程退出时主动终止，
/// 并通过独立的冷启动就绪握手与后台预热，避免单文件进程冷启动超过单次查询超时导致连续超时死循环。
/// </summary>
internal sealed class UiaClient : IDisposable
{
    const long RewarmCooldownMs = 5_000;

    readonly DiagnosticLog _log;
    readonly Func<ProcessStartInfo> _startInfoFactory;
    readonly int _startupTimeoutMs;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly IntPtr _job = CreateKillOnCloseJob();
    Process? _process;
    volatile bool _hostReady;
    volatile bool _disposed;
    long _lastRewarmTick = long.MinValue;

    public UiaClient(DiagnosticLog log, Func<ProcessStartInfo>? startInfoFactory = null, int startupTimeoutMs = 3000)
    {
        _log = log;
        _startInfoFactory = startInfoFactory ?? DefaultStartInfo;
        _startupTimeoutMs = Math.Max(500, startupTimeoutMs);
    }

    static ProcessStartInfo DefaultStartInfo()
    {
        var encoding = new UTF8Encoding(false);
        return new ProcessStartInfo(Environment.ProcessPath!, $"--uia-host {Environment.ProcessId}")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
            StandardInputEncoding = encoding,
            StandardOutputEncoding = encoding,
        };
    }

    /// <summary>启动辅助进程并完成 UIA 初始化，之后的请求更快。</summary>
    public void WarmUp() => _ = RequestAsync("ping", 0, _startupTimeoutMs);

    public async Task<string?> RequestAsync(string op, long hwnd, int timeoutMs, int? x = null, int? y = null)
    {
        if (_disposed) return null;
        var gateWaitMs = _hostReady ? timeoutMs : Math.Max(timeoutMs, _startupTimeoutMs);
        if (!await _gate.WaitAsync(gateWaitMs)) return null;
        var shouldRewarm = false;
        try
        {
            if (_disposed) return null;
            var process = await EnsureReadyAsync(timeoutMs);
            if (process is null) return null;

            using var cts = new CancellationTokenSource(timeoutMs);
            var payload = JsonSerializer.Serialize(new UiaRequest(op, hwnd, x, y)) + "\n";
            await process.StandardInput.WriteAsync(payload.AsMemory(), cts.Token);
            await process.StandardInput.FlushAsync(cts.Token);
            var line = await process.StandardOutput.ReadLineAsync(cts.Token);
            if (line is null)
            {
                Stop($"{op} host exited");
                shouldRewarm = op != "ping";
                return null;
            }
            return JsonSerializer.Deserialize<UiaResponse>(line)?.Text;
        }
        catch (OperationCanceledException)
        {
            Stop($"{op} timeout");
            shouldRewarm = op != "ping";
            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or ObjectDisposedException)
        {
            Stop($"{op} {ex.GetType().Name}");
            shouldRewarm = op != "ping";
            return null;
        }
        finally
        {
            _gate.Release();
            if (shouldRewarm) ScheduleRewarm();
        }
    }

    async Task<Process?> EnsureReadyAsync(int requestTimeoutMs)
    {
        if (_process is { HasExited: false } existing && _hostReady) return existing;
        if (_process is not null) Stop("host not ready");

        Process? started = null;
        try
        {
            started = Process.Start(_startInfoFactory());
            if (started is not null && _job != IntPtr.Zero)
                NativeMethods.AssignProcessToJobObject(_job, started.Handle);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _log.Event("uia-host", "start failed " + ex.GetType().Name);
            started?.Dispose();
            return null;
        }
        if (started is null) return null;
        _process = started;
        if (_disposed)
        {
            Stop("disposed");
            return null;
        }

        try
        {
            using var startCts = new CancellationTokenSource(Math.Max(requestTimeoutMs, _startupTimeoutMs));
            var readyLine = await started.StandardOutput.ReadLineAsync(startCts.Token);
            if (_disposed)
            {
                Stop("disposed");
                return null;
            }
            if (readyLine is null || JsonSerializer.Deserialize<UiaResponse>(readyLine)?.Text != "ready")
            {
                Stop("startup invalid ready");
                return null;
            }
            _hostReady = true;
            return started;
        }
        catch (OperationCanceledException)
        {
            Stop("startup timeout");
            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or ObjectDisposedException)
        {
            Stop("startup " + ex.GetType().Name);
            return null;
        }
    }

    void ScheduleRewarm()
    {
        if (_disposed) return;
        var now = Environment.TickCount64;
        var last = Volatile.Read(ref _lastRewarmTick);
        if (last != long.MinValue && now - last < RewarmCooldownMs) return;
        if (Interlocked.CompareExchange(ref _lastRewarmTick, now, last) != last) return;
        _ = Task.Run(WarmUp);
    }

    void Stop(string reason)
    {
        _hostReady = false;
        _log.Event("uia-host", reason);
        try { if (_process is { HasExited: false }) _process.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ObjectDisposedException) { }
        _process?.Dispose();
        _process = null;
    }

    static IntPtr CreateKillOnCloseJob()
    {
        var job = NativeMethods.CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return IntPtr.Zero;
        var info = new NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new NativeMethods.JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = NativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
            },
        };
        if (!NativeMethods.SetInformationJobObject(job, NativeMethods.JobObjectExtendedLimitInformation,
                ref info, (uint)Marshal.SizeOf<NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        {
            NativeMethods.CloseHandle(job);
            return IntPtr.Zero;
        }
        return job;
    }

    public void Dispose()
    {
        _disposed = true;
        _hostReady = false;
        // 先关闭标准输入让辅助进程正常退出，若卡在第三方 COM 中再兜底强杀，绝不留僵尸进程
        var p = _process;
        _process = null;
        if (p is not null)
        {
            try { p.StandardInput.Close(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException) { }
            try
            {
                if (!p.HasExited && !p.WaitForExit(150))
                {
                    p.Kill();
                    p.WaitForExit(1000);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ObjectDisposedException) { }
            p.Dispose();
        }
        if (_job != IntPtr.Zero) NativeMethods.CloseHandle(_job);
    }
}
