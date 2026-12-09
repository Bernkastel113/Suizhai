namespace Suizhai.Core.Settings;

public static class DataLocation
{
    /// <summary>尝试在目录里写一个临时文件。可写返回 null，否则返回原因。</summary>
    public static string? CheckWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return "没有写入权限";
        }
        catch (IOException ex)
        {
            return ex.Message;
        }
    }

    static readonly (string Marker, string Name)[] SyncMarkers =
    [
        ("OneDrive", "OneDrive"),
        ("坚果云", "坚果云"),
        ("Nutstore", "坚果云"),
        ("BaiduNetdisk", "百度网盘"),
        ("BaiduSyncdisk", "百度网盘"),
        ("百度网盘", "百度网盘"),
        ("百度云同步盘", "百度网盘"),
        ("Dropbox", "Dropbox"),
        ("iCloudDrive", "iCloud"),
        ("Google Drive", "Google Drive"),
        ("阿里云盘", "阿里云盘"),
        ("WPS网盘", "WPS 云盘"),
    ];

    /// <summary>判断目录是否位于常见同步盘中，返回同步服务名称。</summary>
    public static string? DetectSyncService(string directory)
    {
        var full = Path.GetFullPath(directory).TrimEnd('\\') + "\\";
        foreach (var variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            var root = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrEmpty(root) && full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return "OneDrive";
        }
        var segments = full.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (var (marker, name) in SyncMarkers)
            if (segments.Any(s => s.Contains(marker, StringComparison.OrdinalIgnoreCase)))
                return name;
        return null;
    }
}
