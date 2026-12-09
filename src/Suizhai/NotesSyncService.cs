using System.Windows.Threading;
using Suizhai.Core.Export;
using Suizhai.Core.Storage;

namespace Suizhai;

/// <summary>
/// 在后台把摘录同步到笔记文件夹。数据有变动后等 3 秒再同步（连续修改只同步一次），
/// 同步在后台线程进行，同一时间只跑一次；跑的时候又有变动，跑完再补一次。
/// </summary>
public sealed class NotesSyncService : IDisposable
{
    readonly AppServices _services;
    readonly DispatcherTimer _debounce;
    readonly CancellationTokenSource _cts = new();
    DispatcherTimer? _startupTimer;
    bool _running;
    bool _pending;

    public DateTime? LastRunAt { get; private set; }
    public NotesSyncResult? LastResult { get; private set; }
    public string? LastError { get; private set; }

    /// <summary>一次同步结束（成功或失败），设置窗口据此刷新状态。在界面线程触发。</summary>
    public event Action? Completed;

    public NotesSyncService(AppServices services, Dispatcher dispatcher)
    {
        _services = services;
        _debounce = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(3) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            _ = RunAsync();
        };
        services.DataChanged += Schedule;
    }

    bool Enabled => !_cts.IsCancellationRequested && _services.Settings is { NotesSyncEnabled: true, NotesSyncFolder.Length: > 0 };

    /// <summary>启动后补一次同步（可能在别处改过文件或换过文件夹），稍等一会儿再做，不拖慢启动。</summary>
    public void RunAfterStartup(TimeSpan delay)
    {
        if (_cts.IsCancellationRequested) return;
        _startupTimer?.Stop();
        _startupTimer = new DispatcherTimer(DispatcherPriority.Background, _debounce.Dispatcher) { Interval = delay };
        _startupTimer.Tick += (_, _) =>
        {
            _startupTimer?.Stop();
            _startupTimer = null;
            _ = RunAsync();
        };
        _startupTimer.Start();
    }

    /// <summary>稍后同步一次（数据刚变动时调用）。</summary>
    public void Schedule()
    {
        if (!Enabled) return;
        if (!_debounce.Dispatcher.CheckAccess())
        {
            _debounce.Dispatcher.BeginInvoke(Schedule, DispatcherPriority.Background);
            return;
        }
        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>立即同步。没开启时什么都不做。</summary>
    public async Task RunAsync()
    {
        if (!Enabled) return;
        if (_running)
        {
            _pending = true;
            return;
        }
        _running = true;
        var token = _cts.Token;
        try
        {
            await _services.MaintenanceGate.WaitAsync(token);
            try
            {
                if (!Enabled) return;
                var folder = _services.Settings.NotesSyncFolder!;
                var result = await Task.Run(() =>
                {
                    var images = _services.Attachments.All()
                        .Where(a => AttachmentStore.IsValidFileName(a.FileName))
                        .GroupBy(a => a.ExcerptId)
                        .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(_services.Attachments.PathOf).ToList());
                    return NotesSync.Run(folder, _services.Excerpts.AllWithSourceKeys(), _services.Excerpts.SourceTitleOverrides(),
                        id => images.TryGetValue(id, out var list) ? list : []);
                }, token);
                LastResult = result;
                LastError = null;
                if (result.Written > 0 || result.Deleted > 0)
                    _services.Log.Event("sync", $"written={result.Written} deleted={result.Deleted} skipped={result.SkippedModified.Count}");
            }
            finally
            {
                _services.MaintenanceGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // 文件夹不可用（U 盘拔了、网盘没登录、没有权限）：只记下来，在设置里显示，不弹窗打扰
            LastError = ex.Message;
            _services.Log.Event("sync", "failed " + ex.GetType().Name);
        }
        finally
        {
            LastRunAt = DateTime.Now;
            _running = false;
            if (!_cts.IsCancellationRequested) Completed?.Invoke();
        }
        if (_pending && !_cts.IsCancellationRequested)
        {
            _pending = false;
            await RunAsync();
        }
    }

    public void Dispose()
    {
        _services.DataChanged -= Schedule;
        _debounce.Stop();
        _startupTimer?.Stop();
        _startupTimer = null;
        _cts.Cancel();
        _cts.Dispose();
    }
}
