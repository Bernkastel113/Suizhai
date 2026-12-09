using System.Windows;
using Suizhai.Core.Settings;

namespace Suizhai.Startup;

/// <summary>启动时确定数据目录、检查能否写入和是否在网盘同步目录里，然后打开数据库。出问题时弹窗说明原因。</summary>
internal static class DataBootstrap
{
    /// <summary>默认是程序旁边的 data 文件夹；调试时可以用 --data 指定。</summary>
    public static string ResolveDirectory(string[] args)
    {
        var i = Array.IndexOf(args, "--data");
        if (i >= 0 && i + 1 < args.Length) return Path.GetFullPath(args[i + 1]);
        return Path.Combine(AppContext.BaseDirectory, "data");
    }

    /// <summary>检查数据目录并打开数据库。失败（或用户选择不继续）时返回 null，程序应当退出。</summary>
    public static AppServices? Open(string dataDir)
    {
        if (!Prepare(dataDir, out var settings)) return null;
        try
        {
            return new AppServices(dataDir, settings!);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"打开数据库失败：\n\n{ex.Message}", "随摘无法启动", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
    }

    static bool Prepare(string dataDir, out AppSettings? settings)
    {
        settings = null;
        // SQLite 不支持超过 260 个字符的文件路径（未开启系统长路径支持时）
        if (Path.Combine(dataDir, "suizhai.db-journal").Length >= 260)
        {
            MessageBox.Show(
                $"随摘所在的文件夹路径太长（超过 260 个字符），数据库无法打开：\n\n{dataDir}\n\n请把随摘移到路径较短的位置，例如 D:\\工具\\随摘。",
                "随摘无法启动", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        if (DataLocation.CheckWritable(dataDir) is { } problem)
        {
            MessageBox.Show(
                $"无法在下面的位置保存数据（{problem}）：\n\n{dataDir}\n\n请把随摘整个文件夹移到可写的位置（例如 D:\\工具\\随摘），不要放在 Program Files 等系统目录中。",
                "随摘无法启动", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        settings = AppSettings.Load(Path.Combine(dataDir, "settings.json"));
        if (DataLocation.DetectSyncService(dataDir) is { } service &&
            !string.Equals(settings.SyncWarningAcceptedFor, dataDir, StringComparison.OrdinalIgnoreCase))
        {
            var answer = MessageBox.Show(
                $"数据目录位于 {service} 同步文件夹中：\n\n{dataDir}\n\n同步软件在随摘写入时上传或替换数据库文件，可能导致数据损坏或丢失。建议把随摘移到不同步的文件夹。\n\n仍然在这里继续使用吗？",
                "随摘", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return false;
            settings.SyncWarningAcceptedFor = dataDir;
            settings.Save(Path.Combine(dataDir, "settings.json"));
        }
        return true;
    }
}
