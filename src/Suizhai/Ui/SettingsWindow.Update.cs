using System.Net.Http;
using System.Windows;
using Microsoft.Data.Sqlite;
using Suizhai.Core.Update;
using Suizhai.Update;

namespace Suizhai.Ui;

public partial class SettingsWindow
{
    readonly UpdateService _updater = new();
    CancellationTokenSource? _updateCts;
    ReleaseInfo? _availableRelease;
    bool? _canSelfUpdateCached;
    string? _selfUpdateBlockedReason;
    bool _checkingUpdate;
    bool _downloadingUpdate;
    bool _applyingUpdate;

    async Task<(bool CanUpdate, string? Reason)> CheckCanSelfUpdateAsync()
    {
        if (_canSelfUpdateCached is { } cached) return (cached, _selfUpdateBlockedReason);
        var result = await Task.Run(() =>
        {
            var ok = UpdateService.CanSelfUpdate(out var reason);
            return (ok, reason);
        });
        _canSelfUpdateCached = result.ok;
        _selfUpdateBlockedReason = result.reason;
        return result;
    }

    async void OnCheckUpdate(object sender, RoutedEventArgs e)
    {
        if (_downloadingUpdate || _applyingUpdate) return;
        if (_checkingUpdate)
        {
            _updateCts?.Cancel();
            return;
        }

        _availableRelease = null;
        _canSelfUpdateCached = null;
        _selfUpdateBlockedReason = null;
        InstallUpdateButton.Visibility = Visibility.Collapsed;
        OpenReleaseButton.Visibility = Visibility.Collapsed;
        UpdateNotesPanel.Visibility = Visibility.Collapsed;

        using var cts = new CancellationTokenSource();
        _updateCts = cts;
        _checkingUpdate = true;
        CheckUpdateButton.Content = "取消检查";
        SetUpdateProgress(visible: true, indeterminate: true, value: 0);
        SetUpdateStatus("正在连接 GitHub 检查最新版本…");

        try
        {
            var result = await _updater.CheckForUpdatesAsync(cts.Token);
            if (_closed) return;

            if (result.HasUpdate && result.Latest is { } latest)
            {
                _availableRelease = latest;
                var sizeHint = latest.ZipSize > 0 ? $"（约 {FormatMegabytes(latest.ZipSize)}）" : "";
                var (canSelf, selfReason) = await CheckCanSelfUpdateAsync();
                if (_closed) return;

                InstallUpdateButton.Content = "下载并更新";
                InstallUpdateButton.IsEnabled = canSelf;
                InstallUpdateButton.Visibility = Visibility.Visible;
                OpenReleaseButton.Visibility = Visibility.Visible;

                UpdateNotesHeading.Text = $"v{latest.Version} 更新内容";
                UpdateNotesBox.Text = string.IsNullOrWhiteSpace(latest.ReleaseNotes)
                    ? "请点击“前往下载页”查看本次更新说明。"
                    : latest.ReleaseNotes;
                UpdateNotesPanel.Visibility = Visibility.Visible;

                SetUpdateStatus(canSelf
                    ? $"发现新版本 v{latest.Version}{sizeHint}。点击“下载并更新”将自动备份数据、校验 SHA-256 并重启生效。"
                    : $"发现新版本 v{latest.Version}{sizeHint}。{selfReason}", error: !canSelf);
            }
            else if (result.Latest is null)
            {
                OpenReleaseButton.Visibility = Visibility.Visible;
                SetUpdateStatus("未检测到可用的 Windows 便携版发布包，可前往 GitHub Releases 页面查看。", error: true);
            }
            else
            {
                SetUpdateStatus($"当前已是最新版本（v{result.CurrentVersion}）。");
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            if (!_closed) SetUpdateStatus("已取消检查更新。");
        }
        catch (OperationCanceledException)
        {
            if (!_closed)
            {
                OpenReleaseButton.Visibility = Visibility.Visible;
                SetUpdateStatus("连接 GitHub 超时，请检查网络或代理设置，也可以直接前往下载页。", error: true);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or System.Text.Json.JsonException)
        {
            if (!_closed)
            {
                OpenReleaseButton.Visibility = Visibility.Visible;
                SetUpdateStatus($"检查更新失败：{ex.Message}", error: true);
            }
        }
        finally
        {
            if (ReferenceEquals(_updateCts, cts)) _updateCts = null;
            _checkingUpdate = false;
            if (!_closed)
            {
                CheckUpdateButton.Content = _availableRelease is null ? "检查更新" : "重新检查";
                SetUpdateProgress(visible: false, indeterminate: false, value: 0);
            }
        }
    }

    async void OnInstallUpdate(object sender, RoutedEventArgs e)
    {
        if (_applyingUpdate || _checkingUpdate) return;
        if (_downloadingUpdate)
        {
            _updateCts?.Cancel();
            return;
        }
        if (_availableRelease is not { } release) return;
        var (canSelf, reason) = await CheckCanSelfUpdateAsync();
        if (_closed) return;
        if (!canSelf)
        {
            SetUpdateStatus(reason ?? "当前环境无法自动更新，请前往下载页手动更新。", error: true);
            return;
        }

        using var cts = new CancellationTokenSource();
        _updateCts = cts;
        _downloadingUpdate = true;
        CheckUpdateButton.IsEnabled = false;
        InstallUpdateButton.Content = "取消下载";
        SetUpdateProgress(visible: true, indeterminate: true, value: 0);
        SetUpdateStatus("正在准备下载更新包…");

        var progress = new Progress<UpdateProgress>(p =>
        {
            if (_closed || !_downloadingUpdate || _applyingUpdate || cts.IsCancellationRequested) return;
            if (p.Fraction is { } fraction)
            {
                SetUpdateProgress(visible: true, indeterminate: false, value: fraction * 100);
                var detail = p.TotalBytes is > 0
                    ? $" {fraction * 100:0}%（{FormatMegabytes(p.BytesReceived)} / {FormatMegabytes(p.TotalBytes.Value)}）"
                    : $" {FormatMegabytes(p.BytesReceived)}";
                SetUpdateStatus(p.Stage + detail);
            }
            else
            {
                SetUpdateProgress(visible: true, indeterminate: true, value: 0);
                SetUpdateStatus(p.Stage);
            }
        });

        StagedUpdate? staged = null;
        var holdingGate = false;
        var launchedRestart = false;
        try
        {
            staged = await _updater.DownloadAndStageAsync(release, UpdateService.DefaultUpdatesRoot, progress, cts.Token);
            if (_closed || cts.IsCancellationRequested)
            {
                CleanupStaged(staged);
                if (!_closed) SetUpdateStatus("已取消下载更新。");
                return;
            }

            // 下载并校验完毕：先处理未应用的翻译设置与未保存摘录，再进入不可打断的备份与替换窗口
            if (HasPendingTranslationChanges())
            {
                var answer = MessageBox.Show(this, "翻译设置修改尚未应用，是否在重启更新前应用这些改动？", "随摘 · 版本更新",
                    MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Cancel)
                {
                    CleanupStaged(staged);
                    SetUpdateStatus("已取消重启更新，现有数据与程序未改动。");
                    return;
                }
                if (answer == MessageBoxResult.Yes && !TryApplyTranslation())
                {
                    CleanupStaged(staged);
                    ShowTranslationPage();
                    return;
                }
            }
            if (!App.Current.ConfirmExitWithUnsavedCheck())
            {
                CleanupStaged(staged);
                SetUpdateStatus("已取消重启更新，现有数据与程序未改动。");
                return;
            }

            _applyingUpdate = true;
            App.Current.IsApplyingUpdate = true;
            SetBackupBusy(true);
            InstallUpdateButton.IsEnabled = false;
            OpenReleaseButton.IsEnabled = false;
            SetUpdateProgress(visible: true, indeterminate: true, value: 0);
            SetUpdateStatus("校验通过，更新前正在备份当前数据…");

            // 持有 MaintenanceGate 覆盖整个备份、替换与退出阶段，阻止后台备份/同步或恢复按钮并发读写数据库
            await _services.MaintenanceGate.WaitAsync();
            holdingGate = true;
            await Task.Run(() => _services.Backup.CreateBackup(null));
            _services.Log.Event("update", "pre-update backup created");

            if (!_closed) SetUpdateStatus($"正在应用 v{release.Version} 并重启随摘…");

            var relaunchArgs = App.Current.BuildUpdateRelaunchArgs(_updater.CurrentVersion.ToString());
            await Task.Run(() => UpdateService.ApplyAndLaunch(staged, relaunchArgs));
            staged = null; // 已交接给新版本进程
            launchedRestart = true;
            _services.Log.Event("update", $"launching v{release.Version}");

            _applyingUpdate = false;
            _downloadingUpdate = false;
            App.Current.IsApplyingUpdate = false;
            App.Current.BeginUpdateExit();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            CleanupStaged(staged);
            if (!_closed) SetUpdateStatus("已取消下载更新。");
        }
        catch (OperationCanceledException)
        {
            CleanupStaged(staged);
            _services.Log.Event("update", "timeout");
            if (!_closed)
            {
                OpenReleaseButton.Visibility = Visibility.Visible;
                SetUpdateStatus("下载更新超时，请检查网络或代理后重试，也可以直接前往下载页。", error: true);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException
            or InvalidOperationException or SqliteException or System.ComponentModel.Win32Exception)
        {
            CleanupStaged(staged);
            _services.Log.Event("update", "failed " + ex.GetType().Name);
            if (!_closed)
            {
                OpenReleaseButton.Visibility = Visibility.Visible;
                SetUpdateStatus($"更新失败：{ex.Message}", error: true);
            }
        }
        finally
        {
            if (holdingGate && !launchedRestart) _services.MaintenanceGate.Release();
            if (ReferenceEquals(_updateCts, cts)) _updateCts = null;
            _downloadingUpdate = false;
            _applyingUpdate = false;
            App.Current.IsApplyingUpdate = false;
            if (!launchedRestart) SetBackupBusy(false);
            if (!_closed && !launchedRestart)
            {
                CheckUpdateButton.IsEnabled = true;
                InstallUpdateButton.IsEnabled = _availableRelease is not null && _canSelfUpdateCached == true;
                InstallUpdateButton.Content = "下载并更新";
                OpenReleaseButton.IsEnabled = true;
                SetUpdateProgress(visible: false, indeterminate: false, value: 0);
            }
        }
    }

    void OnOpenReleasePage(object sender, RoutedEventArgs e) =>
        ShellLaunch.OpenUrl(_availableRelease?.HtmlUrl.AbsoluteUri ?? UpdateService.ReleasesPageUrl);

    void SetUpdateStatus(string text, bool error = false)
    {
        UpdateStatusText.Text = text;
        UpdateStatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        UpdateStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, error ? "ErrorInkBrush" : "BrandBrush");
    }

    void SetUpdateProgress(bool visible, bool indeterminate, double value)
    {
        UpdateProgressBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgressBar.IsIndeterminate = indeterminate;
        if (!indeterminate) UpdateProgressBar.Value = Math.Clamp(value, 0, 100);
    }

    static string FormatMegabytes(long bytes) =>
        bytes < 1024 * 1024 ? $"{Math.Max(1, bytes / 1024.0):0.#} KB" : $"{bytes / (1024.0 * 1024.0):0.0} MB";

    static void CleanupStaged(StagedUpdate? staged)
    {
        if (staged is null) return;
        var runDir = Directory.GetParent(staged.StageDirectory)?.FullName ?? staged.StageDirectory;
        UpdatePackage.TryDeleteDirectory(runDir);
    }
}
