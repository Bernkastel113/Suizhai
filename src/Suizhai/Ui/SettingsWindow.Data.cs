using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using Suizhai.Core.Storage;

namespace Suizhai.Ui;

public partial class SettingsWindow
{
    // ---------- 同步到笔记 ----------

    void OnNotesSyncChanged(object sender, RoutedEventArgs e)
    {
        var settings = _services.Settings;
        if (NotesSyncBox.IsChecked == true && settings.NotesSyncFolder is null)
        {
            if (PickFolder("选择笔记文件夹", null, m => NotesSyncStatus.Text = m) is not { } folder)
            {
                NotesSyncBox.IsChecked = false;
                if (NotesSyncStatus.Text.Length == 0) NotesSyncStatus.Text = "开启同步前请先选择笔记文件夹。";
                return;
            }
            settings.NotesSyncFolder = folder;
        }
        settings.NotesSyncEnabled = NotesSyncBox.IsChecked == true;
        Save();
        UpdateNotesStatus();
        if (settings.NotesSyncEnabled && App.Current.NotesSync is { } sync)
            App.Current.SafeFireAndForget(sync.RunAsync(), "notes-sync");
    }

    void OnChooseNotesFolder(object sender, RoutedEventArgs e)
    {
        var settings = _services.Settings;
        if (PickFolder("选择笔记文件夹", settings.NotesSyncFolder, m => NotesSyncStatus.Text = m) is not { } folder) return;
        settings.NotesSyncFolder = folder;
        settings.NotesSyncEnabled = true;
        NotesSyncBox.IsChecked = true;
        Save();
        UpdateNotesStatus();
        try
        {
            var others = Directory.EnumerateFiles(folder, "*.md").Any() && !File.Exists(Path.Combine(folder, Core.Export.NotesSync.ManifestName));
            NotesSyncStatus.Text = others ? "这个文件夹里已经有笔记。随摘只会新建自己的文件，不会改动它们。正在同步…" : "正在同步…";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (App.Current.NotesSync is { } sync) App.Current.SafeFireAndForget(sync.RunAsync(), "notes-sync");
    }

    void OnOpenNotesFolder(object sender, RoutedEventArgs e) =>
        ShellLaunch.OpenFolder(_services.Settings.NotesSyncFolder);

    async void OnSyncNow(object sender, RoutedEventArgs e)
    {
        var settings = _services.Settings;
        if (settings.NotesSyncFolder is null)
        {
            NotesSyncStatus.Text = "请先选择笔记文件夹。";
            return;
        }
        NotesSyncBox.IsChecked = true;
        settings.NotesSyncEnabled = true;
        Save();
        NotesSyncStatus.Text = "正在同步…";
        try
        {
            if (App.Current.NotesSync is { } sync) await sync.RunAsync();
        }
        catch (Exception ex)
        {
            if (!_closed) NotesSyncStatus.Text = $"同步失败：{ex.Message}";
        }
    }

    void UpdateNotesStatus()
    {
        if (_closed) return;
        var settings = _services.Settings;
        NotesFolderBox.Text = settings.NotesSyncFolder ?? "";
        if (settings.NotesSyncFolder is null)
        {
            NotesSyncStatus.Text = "";
            return;
        }
        if (App.Current.NotesSync is not { } sync) return;
        if (sync.LastError is { } error)
            NotesSyncStatus.Text = $"上次同步失败（{sync.LastRunAt:HH:mm}）：{error}";
        else if (sync.LastResult is { } r)
        {
            var text = $"上次同步 {sync.LastRunAt:HH:mm}：共 {r.Total} 个文件";
            if (r.Written > 0) text += $"，更新了 {r.Written} 个";
            if (r.Deleted > 0) text += $"，删除了 {r.Deleted} 个";
            if (r.SkippedModified.Count > 0) text += $"。{r.SkippedModified.Count} 个文件你改过，没有覆盖：{string.Join("、", r.SkippedModified.Take(3))}{(r.SkippedModified.Count > 3 ? " 等" : "")}";
            NotesSyncStatus.Text = text + "。";
        }
        else
            NotesSyncStatus.Text = settings.NotesSyncEnabled ? "已开启，随摘运行时自动同步。" : "已关闭。";
    }

    // ---------- 数据与备份 ----------

    bool _backupBusy;

    void SetBackupBusy(bool busy)
    {
        _backupBusy = busy;
        if (_closed) return;
        BackupNowButton.IsEnabled = !busy;
        BackupToButton.IsEnabled = !busy;
        RestoreButton.IsEnabled = !busy;
        Cursor = busy ? System.Windows.Input.Cursors.Wait : null;
    }

    void LoadAutoBackupSettings()
    {
        var s = _services.Settings;
        AutoBackupBox.IsChecked = s.AutoBackupEnabled;
        AutoBackupKeepBox.ItemsSource = KeepOptions;
        AutoBackupKeepBox.SelectedItem = KeepOptions.MinBy(o => Math.Abs(o.Value - s.AutoBackupKeep));
        UpdateAutoBackupStatus();
    }

    async void UpdateAutoBackupStatus()
    {
        try
        {
            var (last, count) = await Task.Run(() => (_services.Backup.LastAutoBackupTime(), _services.Backup.AutoBackups().Count)).ConfigureAwait(false);
            if (_closed || Dispatcher.HasShutdownStarted) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closed) return;
                AutoBackupStatus.Text = last is { } t
                    ? $"最近一次自动备份：{t:yyyy-MM-dd HH:mm}，目前共 {count} 份，保存在 backups 文件夹。"
                    : "还没有自动备份。开启后，随摘运行时每天会备份一次。";
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            if (_closed || Dispatcher.HasShutdownStarted) return;
            try { await Dispatcher.InvokeAsync(() => { if (!_closed) AutoBackupStatus.Text = ""; }); }
            catch (TaskCanceledException) { }
        }
    }

    async void OnAutoBackupChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var settings = _services.Settings;
        settings.AutoBackupEnabled = AutoBackupBox.IsChecked == true;
        var oldKeep = settings.AutoBackupKeep;
        var newKeep = (AutoBackupKeepBox.SelectedItem as Option)?.Value ?? 14;
        settings.AutoBackupKeep = newKeep;
        Save();
        if (newKeep < oldKeep)
        {
            await _services.MaintenanceGate.WaitAsync().ConfigureAwait(false);
            try { await Task.Run(() => _services.Backup.PruneAutoBackups(newKeep)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            finally { _services.MaintenanceGate.Release(); }
        }
        if (!_closed && !Dispatcher.HasShutdownStarted)
            await Dispatcher.InvokeAsync(() => { if (!_closed) UpdateAutoBackupStatus(); });
    }

    void OnOpenDataFolder(object sender, RoutedEventArgs e) =>
        ShellLaunch.OpenFolder(_services.DataDirectory);

    void OnBackupNow(object sender, RoutedEventArgs e) => _ = BackupAsync(null);

    void OnBackupTo(object sender, RoutedEventArgs e)
    {
        if (_backupBusy) return;
        var dialog = new SaveFileDialog
        {
            Title = "备份到",
            FileName = Path.GetFileName(_services.Backup.DefaultBackupPath()),
            Filter = "随摘备份（含图片） (*.zip)|*.zip",
            OverwritePrompt = false,
        };
        if (dialog.ShowDialog(this) == true) _ = BackupAsync(dialog.FileName);
    }

    async Task BackupAsync(string? path)
    {
        if (_backupBusy) return;
        SetBackupBusy(true);
        try
        {
            await _services.MaintenanceGate.WaitAsync().ConfigureAwait(false);
            string saved;
            try
            {
                saved = await Task.Run(() => _services.Backup.CreateBackup(path)).ConfigureAwait(false);
            }
            finally
            {
                _services.MaintenanceGate.Release();
            }
            _services.Log.Event("backup", "created");
            if (_closed || Dispatcher.HasShutdownStarted) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closed) return;
                UpdateAutoBackupStatus();
                if (MessageBox.Show(this, $"已备份到：\n\n{saved}\n\n要打开所在文件夹吗？", "备份完成",
                        MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                    ShellLaunch.RevealFile(saved);
            });
        }
        catch (Exception ex)
        {
            if (!_closed && !Dispatcher.HasShutdownStarted)
                await Dispatcher.InvokeAsync(() =>
                {
                    if (!_closed) MessageBox.Show(this, $"备份失败：{ex.Message}", "随摘", MessageBoxButton.OK, MessageBoxImage.Error);
                });
        }
        finally
        {
            if (!Dispatcher.HasShutdownStarted)
                await Dispatcher.InvokeAsync(() => SetBackupBusy(false));
            else _backupBusy = false;
        }
    }

    async void OnRestore(object sender, RoutedEventArgs e)
    {
        if (_backupBusy) return;
        var dialog = new OpenFileDialog
        {
            Title = "选择要恢复的备份",
            Filter = "随摘备份 (*.zip;*.db)|*.zip;*.db|所有文件 (*.*)|*.*",
            InitialDirectory = Directory.Exists(_services.Backup.BackupDirectory) ? _services.Backup.BackupDirectory : _services.DataDirectory,
        };
        if (dialog.ShowDialog(this) != true) return;

        var fileName = dialog.FileName;
        SetBackupBusy(true);
        string? problem;
        try
        {
            problem = await Task.Run(() => BackupService.Validate(fileName)).ConfigureAwait(false);
        }
        finally
        {
            if (!Dispatcher.HasShutdownStarted)
                await Dispatcher.InvokeAsync(() => SetBackupBusy(false));
            else _backupBusy = false;
        }
        if (_closed || Dispatcher.HasShutdownStarted) return;
        var confirmed = await Dispatcher.InvokeAsync(() =>
        {
            if (_closed) return false;
            if (problem is not null)
            {
                MessageBox.Show(this, problem, "无法恢复", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return MessageBox.Show(this,
                $"用这个备份替换当前全部数据？\n\n{fileName}\n\n恢复前会自动把当前数据另存一份备份。",
                "从备份恢复", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;
        });
        if (!confirmed) return;

        await Dispatcher.InvokeAsync(() => SetBackupBusy(true));
        try
        {
            await _services.MaintenanceGate.WaitAsync().ConfigureAwait(false);
            string safety;
            int missing;
            try
            {
                (safety, missing) = await Task.Run(() =>
                {
                    var s = _services.Backup.Restore(fileName, out var m);
                    return (s, m);
                }).ConfigureAwait(false);
            }
            finally
            {
                _services.MaintenanceGate.Release();
            }
            ImageHelper.ClearCache();
            _services.Log.Event("backup", "restored");
            _services.NotifyDataChanged();
            if (_closed || Dispatcher.HasShutdownStarted) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closed) return;
                UpdateAutoBackupStatus();
                var note = missing > 0 ? $"\n\n有 {missing} 张图片在备份里找不到（自动备份的图片放在备份文件旁边的 attachments 文件夹里，单独复制备份文件时要一起复制）。" : "";
                MessageBox.Show(this, $"恢复完成。\n\n恢复前的数据已备份到：\n{safety}{note}", "从备份恢复", MessageBoxButton.OK,
                    missing > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            });
        }
        catch (Exception ex)
        {
            if (!_closed && !Dispatcher.HasShutdownStarted)
            {
                var suffix = ex.Message.Contains("回滚", StringComparison.Ordinal) ? "" : "\n\n当前数据未被修改。";
                await Dispatcher.InvokeAsync(() =>
                {
                    if (!_closed) MessageBox.Show(this, $"恢复失败：{ex.Message}{suffix}", "随摘", MessageBoxButton.OK, MessageBoxImage.Error);
                });
            }
        }
        finally
        {
            if (!Dispatcher.HasShutdownStarted)
                await Dispatcher.InvokeAsync(() => SetBackupBusy(false));
            else _backupBusy = false;
        }
    }

    /// <summary>选文件夹，并拒绝放在数据文件夹里面或磁盘根目录。返回 null 表示取消或不合适（已提示）。</summary>
    string? PickFolder(string title, string? current, Action<string> showProblem)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (current is not null && Directory.Exists(current)) dialog.InitialDirectory = current;
        if (dialog.ShowDialog(this) != true) return null;
        var folder = Path.GetFullPath(dialog.FolderName);
        var data = Path.GetFullPath(_services.DataDirectory).TrimEnd('\\') + "\\";
        if ((folder.TrimEnd('\\') + "\\").StartsWith(data, StringComparison.OrdinalIgnoreCase))
        {
            showProblem("不能选随摘的 data 文件夹或它里面的文件夹，请选别的位置。");
            return null;
        }
        if (Path.GetPathRoot(folder)?.TrimEnd('\\') == folder.TrimEnd('\\'))
        {
            showProblem("请选一个文件夹，不要直接选磁盘根目录，可以在里面新建一个“随摘”文件夹。");
            return null;
        }
        return folder;
    }

    async void OnChooseMirror(object sender, RoutedEventArgs e)
    {
        var settings = _services.Settings;
        if (PickFolder("选择第二备份位置", settings.AutoBackupMirrorFolder, m => MirrorStatus.Text = m) is not { } folder) return;
        settings.AutoBackupMirrorFolder = folder;
        Save();
        UpdateMirrorStatus();
        try
        {
            await App.Current.Backups.RunAsync().ConfigureAwait(false);
            if (!_closed && !Dispatcher.HasShutdownStarted)
                await Dispatcher.InvokeAsync(() => { if (!_closed) UpdateMirrorStatus(); });
        }
        catch (Exception ex)
        {
            if (!_closed && !Dispatcher.HasShutdownStarted)
                await Dispatcher.InvokeAsync(() => { if (!_closed) MirrorStatus.Text = $"镜像备份失败：{ex.Message}"; });
        }
    }

    void OnClearMirror(object sender, RoutedEventArgs e)
    {
        _services.Settings.AutoBackupMirrorFolder = null;
        Save();
        UpdateMirrorStatus();
    }

    async void UpdateMirrorStatus()
    {
        var mirror = _services.Settings.AutoBackupMirrorFolder;
        MirrorFolderBox.Text = mirror ?? "";
        if (mirror is not { } folder)
        {
            MirrorStatus.Text = "未设置，只在本机的 backups 文件夹里保留备份。";
            return;
        }
        MirrorStatus.Text = "正在检查第二备份位置…";
        var dataDir = _services.DataDirectory;
        var mirrorError = App.Current.Backups.MirrorError;
        try
        {
            var text = await Task.Run(() =>
            {
                var lines = new List<string>();
                try
                {
                    if (!Directory.Exists(folder))
                        lines.Add("现在找不到这个文件夹（U 盘没插、网盘没登录？）。能访问时，随摘会在一小时内补上最新的备份。");
                    else if (BackupService.MirrorAutoBackups(folder) is { Count: > 0 } mirrorBackups)
                        lines.Add($"那里最近一份：{mirrorBackups[0].LastWriteTime:yyyy-MM-dd HH:mm}，共 {mirrorBackups.Count} 份（份数和本机一样）。");
                    else
                        lines.Add("还没有复制过，正在复制最新的一份…");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    lines.Add($"无法读取这个文件夹：{ex.Message}");
                }
                if (mirrorError is { } error) lines.Add($"上次复制失败：{error}");
                if (string.Equals(Path.GetPathRoot(folder), Path.GetPathRoot(dataDir), StringComparison.OrdinalIgnoreCase))
                    lines.Add($"注意：它和数据在同一个盘（{Path.GetPathRoot(folder)}）上，硬盘坏了会一起丢失，建议选 U 盘、其他硬盘或网盘同步文件夹。");
                return string.Join("\n", lines);
            }).ConfigureAwait(false);
            if (_closed || Dispatcher.HasShutdownStarted) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (!_closed && string.Equals(_services.Settings.AutoBackupMirrorFolder, folder, StringComparison.OrdinalIgnoreCase))
                    MirrorStatus.Text = text;
            });
        }
        catch (TaskCanceledException) { }
    }

    void OnViewLog(object sender, RoutedEventArgs e)
    {
        var path = _services.Log.FilePath;
        if (!File.Exists(path))
        {
            MessageBox.Show(this, "还没有诊断日志。", "诊断日志", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        ShellLaunch.OpenInNotepad(path);
    }

    void OnClearLog(object sender, RoutedEventArgs e)
    {
        try
        {
            _services.Log.Clear();
            MessageBox.Show(this, "诊断日志已清空。", "诊断日志", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (IOException ex)
        {
            MessageBox.Show(this, $"清空失败：{ex.Message}", "诊断日志", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------- 关于 ----------

    const string RepositoryUrl = "https://github.com/Bernkastel113/Suizhai";
    const string IssuesUrl = "https://github.com/Bernkastel113/Suizhai/issues";

    void OnShowOnboarding(object sender, RoutedEventArgs e) => App.Current.ShowOnboarding();

    static string ManualPath => Path.Combine(AppContext.BaseDirectory, "使用说明.md");

    void OnOpenManual(object sender, RoutedEventArgs e) => ShellLaunch.OpenDocument(ManualPath);

    void OnOpenRepository(object sender, RoutedEventArgs e) => ShellLaunch.OpenUrl(RepositoryUrl);

    void OnOpenIssues(object sender, RoutedEventArgs e) => ShellLaunch.OpenUrl(IssuesUrl);
}
