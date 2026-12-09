using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Suizhai.Core.Diagnostics;
using Suizhai.Native;

namespace Suizhai.Capture;

/// <summary>
/// 主进程一侧：管理常驻的 UIA 辅助进程并发送请求。
/// 绑定 Windows Job Object（主进程退出时系统自动清理子进程），请求超时或辅助进程退出时主动终止，下次再按需重启。
/// </summary>
internal sealed class UiaClient(DiagnosticLog log) : IDisposable
{
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly IntPtr _job = CreateKillOnCloseJob();
    Process? _process;
    bool _disposed;

    /// <summary>启动辅助进程并完成 UIA 初始化，之后的请求更快。</summary>
    public void WarmUp() => _ = RequestAsync("ping", 0, 3000);

    public async Task<string?> RequestAsync(string op, long hwnd, int timeoutMs)
    {
        if (_disposed) return null;
        if (!await _gate.WaitAsync(timeoutMs)) return null;
        try
        {
            if (_disposed) return null;
            var process = EnsureStarted();
            if (process is null) return null;

            using var cts = new CancellationTokenSource(timeoutMs);
            var payload = JsonSerializer.Serialize(new UiaRequest(op, hwnd)) + "\n";
            await process.StandardInput.WriteAsync(payload.AsMemory(), cts.Token);
            await process.StandardInput.FlushAsync(cts.Token);
            var read = process.StandardOutput.ReadLineAsync(cts.Token).AsTask();
            var line = await read;
            if (line is null)
            {
                Stop($"{op} host exited");
                return null;
            }
            return JsonSerializer.Deserialize<UiaResponse>(line)?.Text;
        }
        catch (OperationCanceledException)
        {
            Stop($"{op} timeout");
            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or ObjectDisposedException)
        {
            Stop($"{op} {ex.GetType().Name}");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    Process? EnsureStarted()
    {
        if (_process is { HasExited: false }) return _process;
        _process?.Dispose();
        _process = null;
        var encoding = new UTF8Encoding(false);
        var info = new ProcessStartInfo(Environment.ProcessPath!, $"--uia-host {Environment.ProcessId}")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
            StandardInputEncoding = encoding,
            StandardOutputEncoding = encoding,
        };
        try
        {
            _process = Process.Start(info);
            if (_process is not null && _job != IntPtr.Zero)
                NativeMethods.AssignProcessToJobObject(_job, _process.Handle);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            log.Event("uia-host", "start failed " + ex.GetType().Name);
        }
        return _process;
    }

    void Stop(string reason)
    {
        log.Event("uia-host", reason);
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
        // 先关闭标准输入让辅助进程正常退出，若卡在第三方 COM 中再兜底强杀，绝不留僵尸进程
        var p = _process;
        _process = null;
        if (p is not null)
        {
            try { p.StandardInput.Close(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException) { }
            try
            {
                if (!p.HasExited && !p.WaitForExit(150)) p.Kill();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ObjectDisposedException) { }
            p.Dispose();
        }
        if (_job != IntPtr.Zero) NativeMethods.CloseHandle(_job);
    }
}
