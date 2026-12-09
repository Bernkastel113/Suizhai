using System.Windows.Threading;

namespace Suizhai;

/// <summary>
/// 每日自动备份：启动后稍等再做，之后每小时检查一次（程序常驻托盘，可能连续运行好几天）。
/// 今天还没自动备份就在后台做一次，并清理超出保留份数的旧备份；
/// 设置了第二位置时，把最新一份复制过去（那天没复制成功的，之后每小时检查时补上）。失败只记日志，不打扰。
/// </summary>
public sealed class BackupScheduler : IDisposable
{
    readonly AppServices _services;
    readonly DispatcherTimer _timer;
    readonly CancellationTokenSource _cts = new();
    bool _running;
    bool _pending;

    /// <summary>第二备份位置最近一次复制失败的原因（例如 U 盘没插），成功后清空。设置窗口里显示。</summary>
    public string? MirrorError { get; private set; }

    public BackupScheduler(AppServices services, Dispatcher dispatcher)
    {
        _services = services;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(20) };
        _timer.Tick += (_, _) =>
        {
            _timer.Interval = TimeSpan.FromHours(1);
            _ = RunAsync();
        };
    }

    public void Start() => _timer.Start();

    public async Task RunAsync()
    {
        if (_cts.IsCancellationRequested) return;
        var settings = _services.Settings;
        if (string.IsNullOrWhiteSpace(settings.AutoBackupMirrorFolder)) MirrorError = null;
        if (!settings.AutoBackupEnabled) return;
        if (_running)
        {
            _pending = true;
            return;
        }
        _running = true;
        var keep = Math.Clamp(settings.AutoBackupKeep, 1, 365);
        var token = _cts.Token;
        try
        {
            await _services.MaintenanceGate.WaitAsync(token);
            try
            {
                try
                {
                    var path = await Task.Run(() => _services.Backup.RunAutoBackupIfDue(DateTime.Now, keep), token);
                    if (path is not null) _services.Log.Event("backup", "auto created");
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    _services.Log.Event("backup", "auto failed " + ex.GetType().Name);
                }

                var backedUpToday = await Task.Run(() =>
                    _services.Backup.LastAutoBackupTime() is { } last && last.Date == DateTime.Today, token);

                // 回收站自动清理：只在今天的自动备份已经做好之后（清掉的摘录在备份里还能找回）
                if (settings.TrashAutoPurge && backedUpToday && !token.IsCancellationRequested)
                {
                    try
                    {
                        var cutoff = DateTime.UtcNow.AddDays(-Core.Settings.AppSettings.TrashKeepDays);
                        var purged = await Task.Run(() => _services.Excerpts.PurgeTrashOlderThan(cutoff), token);
                        if (purged > 0)
                        {
                            _services.Log.Event("trash", $"auto purged {purged}");
                            _services.NotifyDataChanged();
                        }
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception ex)
                    {
                        _services.Log.Event("trash", "auto purge failed " + ex.GetType().Name);
                    }
                }

                // 没有摘录再用的图片文件：今天的备份做好之后再清理（备份里还留着）
                if (backedUpToday && !token.IsCancellationRequested)
                {
                    try
                    {
                        var removed = await Task.Run(_services.Attachments.CleanupOrphans, token);
                        if (removed > 0) _services.Log.Event("attachments", $"cleaned {removed}");
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception ex)
                    {
                        _services.Log.Event("attachments", "cleanup failed " + ex.GetType().Name);
                    }
                }

                if (settings.AutoBackupMirrorFolder is { Length: > 0 } mirror && !token.IsCancellationRequested)
                {
                    try
                    {
                        var copied = await Task.Run(() => _services.Backup.MirrorLatestAutoBackup(mirror, keep), token);
                        MirrorError = null;
                        if (copied is not null) _services.Log.Event("backup", "mirror copied");
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception ex)
                    {
                        MirrorError = ex.Message;
                        _services.Log.Event("backup", "mirror failed " + ex.GetType().Name);
                    }
                }
            }
            finally
            {
                _services.MaintenanceGate.Release();
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _running = false;
        }
        if (_pending && !_cts.IsCancellationRequested)
        {
            _pending = false;
            await RunAsync();
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _cts.Cancel();
        _cts.Dispose();
    }
}
