using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Suizhai.Core.Settings;

namespace Suizhai.Core.Update;

/// <summary>
/// 便携版更新包的核心解析、完整性校验、安全解压与原子替换/回滚逻辑（纯标准库，无 UI 依赖，便于全覆盖单元测试）。
/// 安全边界：
/// 1. 仅信任 GitHub 官方发布域名的标准 HTTPS 443 链接（重定向每一跳均须校验）。
/// 2. 必须校验 SHA256SUMS.txt 中的 ZIP 哈希（若包含 Suizhai.exe 哈希则一并校验）。
/// 3. 解压采用流式字节上限防 Zip Bomb、拒绝重复条目与路径穿越，仅放行白名单顶层文件，绝不触碰 data/ 目录。
/// 4. 替换前先把新版复制到同盘临时文件（.new），再以两次瞬时同盘重命名完成切换，失败自动回滚并显式报错。
/// </summary>
public static class UpdatePackage
{
    public const string ExecutableName = "Suizhai.exe";
    public const string BackupExecutableSuffix = ".old";
    public const string PendingExecutableSuffix = ".new";
    public const string FailedExecutableSuffix = ".failed";
    public const string DefaultRepositoryPrefix = "https://github.com/Bernkastel113/Suizhai/";
    public const long MaxZipBytes = 512L * 1024 * 1024;
    public const long MaxAuxiliaryFileBytes = 4L * 1024 * 1024;
    public const int MaxChecksumsBytes = 64 * 1024;
    public const int MaxReleaseJsonBytes = 512 * 1024;

    static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "api.github.com",
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
    };

    static readonly HashSet<string> AllowedExtractedFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ExecutableName,
        "使用说明.md",
        "LICENSE",
        "THIRD-PARTY-NOTICES.md",
    };

    /// <summary>检查 URL 是否属于允许的 GitHub 官方 HTTPS（默认端口）发布域名。</summary>
    public static bool IsAllowedUri(Uri? uri) =>
        uri is { IsAbsoluteUri: true, IsDefaultPort: true }
        && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && uri.UserInfo.Length == 0
        && AllowedHosts.Contains(uri.Host);

    /// <summary>解析 GitHub Releases `/releases/latest` 响应 JSON。草稿、预发布、非目标仓库链接或缺少必需附件时返回 null。</summary>
    public static ReleaseInfo? ParseReleaseJson(string json, string expectedRepositoryPrefix = DefaultRepositoryPrefix)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (GetBool(root, "draft") || GetBool(root, "prerelease")) return null;

        var tag = GetString(root, "tag_name")?.Trim();
        if (string.IsNullOrEmpty(tag) || !AppVersion.TryParse(tag, out var version) || version.IsPrerelease) return null;

        var htmlStr = GetString(root, "html_url")?.Trim();
        if (!Uri.TryCreate(htmlStr, UriKind.Absolute, out var htmlUrl)
            || !IsAllowedUri(htmlUrl)
            || !htmlUrl.AbsoluteUri.StartsWith(expectedRepositoryPrefix, StringComparison.OrdinalIgnoreCase))
            return null;

        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

        var exactZipName = $"Suizhai-v{version}-win-x64.zip";
        Uri? zipUrl = null;
        string? zipName = null;
        long zipSize = 0;
        var matchedExactZip = false;
        Uri? checksumsUrl = null;

        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            var name = GetString(asset, "name")?.Trim();
            var urlStr = GetString(asset, "browser_download_url")?.Trim();
            if (string.IsNullOrEmpty(name)
                || !Uri.TryCreate(urlStr, UriKind.Absolute, out var url)
                || !IsAllowedUri(url)
                || !url.AbsoluteUri.StartsWith(expectedRepositoryPrefix, StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                checksumsUrl = url;
            }
            else if (name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase)
                     && name.StartsWith("Suizhai-", StringComparison.OrdinalIgnoreCase))
            {
                var isExact = string.Equals(name, exactZipName, StringComparison.OrdinalIgnoreCase);
                if (isExact || !matchedExactZip)
                {
                    zipUrl = url;
                    zipName = name;
                    zipSize = asset.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number && sz.TryGetInt64(out var n)
                        ? Math.Max(0, n)
                        : 0;
                    if (isExact) matchedExactZip = true;
                }
            }
        }

        if (zipUrl is null || zipName is null || checksumsUrl is null) return null;

        DateTimeOffset? publishedAt = null;
        if (GetString(root, "published_at") is { } pub && DateTimeOffset.TryParse(pub, out var parsedDate))
            publishedAt = parsedDate;

        var body = (GetString(root, "body") ?? "").Replace("\r\n", "\n").Trim();
        return new ReleaseInfo(version, tag, body, htmlUrl, zipUrl, zipName, zipSize, checksumsUrl, publishedAt);
    }

    /// <summary>解析标准 `sha256sum` 格式文本（`<64位十六进制>  <文件名>`）。</summary>
    public static Dictionary<string, string> ParseChecksums(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return map;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var split = line.IndexOfAny([' ', '\t']);
            if (split != 64) continue;
            var hash = line[..64];
            if (!IsHex64(hash)) continue;
            var file = line[(split + 1)..].Trim().TrimStart('*');
            if (file.Length == 0) continue;
            file = Path.GetFileName(file.Replace('\\', '/'));
            if (file.Length > 0) map[file] = hash.ToLowerInvariant();
        }
        return map;
    }

    /// <summary>流式计算文件 SHA-256（小写十六进制），支持随时取消。</summary>
    public static string ComputeSha256Hex(string filePath, CancellationToken cancellationToken = default)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920);
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hasher.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>
    /// 校验已下载的更新包 SHA-256，防 Zip Bomb / 重复条目安全解压白名单文件，并二次校验 Suizhai.exe 的 x64 PE 头与哈希。
    /// </summary>
    public static StagedUpdate VerifyAndStageZip(
        string zipPath,
        string checksumsText,
        string expectedZipFileName,
        string stageDirectory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var checksums = ParseChecksums(checksumsText);
        if (!checksums.TryGetValue(Path.GetFileName(expectedZipFileName), out var expectedZipHash))
            throw new InvalidDataException($"校验文件 SHA256SUMS.txt 中缺少 {expectedZipFileName} 的哈希记录，已中止更新。");

        var actualZipHash = ComputeSha256Hex(zipPath, cancellationToken);
        if (!string.Equals(actualZipHash, expectedZipHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("下载的更新包 SHA-256 校验未通过，文件可能已损坏或被篡改，已中止更新。");

        if (Directory.Exists(stageDirectory)) Directory.Delete(stageDirectory, recursive: true);
        Directory.CreateDirectory(stageDirectory);

        try
        {
            var auxiliary = new List<string>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? stagedExe = null;
            var rootPrefix = DirectoryPrefix(stageDirectory);

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                var wrapperFolder = DetectSingleWrapperFolder(archive);
                foreach (var entry in archive.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.IsNullOrEmpty(entry.Name)) continue; // 目录项
                    var normalized = entry.FullName.Replace('\\', '/');
                    if (normalized.StartsWith('/') || normalized.Contains("..", StringComparison.Ordinal))
                        throw new InvalidDataException($"更新包包含不安全路径：{entry.FullName}");

                    var relative = wrapperFolder is not null && normalized.StartsWith(wrapperFolder, StringComparison.OrdinalIgnoreCase)
                        ? normalized[wrapperFolder.Length..]
                        : normalized;

                    // 绝不允许更新包覆盖 data/ 目录或嵌套任意子目录
                    if (relative.Contains('/')) continue;
                    if (!AllowedExtractedFiles.Contains(relative)) continue;
                    if (!seenNames.Add(relative))
                        throw new InvalidDataException($"更新包包含重复文件：{relative}");

                    var targetPath = Path.GetFullPath(Path.Combine(stageDirectory, relative));
                    if (!targetPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"更新包路径越界：{entry.FullName}");

                    var isExe = string.Equals(relative, ExecutableName, StringComparison.OrdinalIgnoreCase);
                    ExtractEntryLimited(entry, targetPath, isExe ? MaxZipBytes : MaxAuxiliaryFileBytes, cancellationToken);

                    if (isExe) stagedExe = targetPath;
                    else auxiliary.Add(targetPath);
                }
            }

            if (stagedExe is null || !File.Exists(stagedExe))
                throw new InvalidDataException($"更新包中未找到 {ExecutableName}，无法应用更新。");

            if (!HasValidX64PeHeader(stagedExe))
                throw new InvalidDataException($"解压出的 {ExecutableName} 不是有效的 Windows x64 可执行文件。");

            if (checksums.TryGetValue(ExecutableName, out var expectedExeHash))
            {
                var actualExeHash = ComputeSha256Hex(stagedExe, cancellationToken);
                if (!string.Equals(actualExeHash, expectedExeHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"解压出的 {ExecutableName} SHA-256 校验未通过，已中止更新。");
            }

            return new StagedUpdate(stageDirectory, stagedExe, auxiliary);
        }
        catch
        {
            TryDeleteDirectory(stageDirectory);
            throw;
        }
    }

    /// <summary>
    /// 用已校验的暂存更新包原地替换便携版程序并启动新实例。
    /// 先把新版复制到同盘 `.new`，再做两次同盘原子改名，任何步骤失败都会尝试回滚并在无法回滚时显式报告。
    /// </summary>
    public static void ApplyStagedUpdate(
        StagedUpdate staged,
        string installDirectory,
        string currentExecutablePath,
        Func<string, bool> launchNewInstance)
    {
        var fullInstallDir = Path.GetFullPath(installDirectory);
        var fullCurrentExe = Path.GetFullPath(currentExecutablePath);
        var installPrefix = DirectoryPrefix(fullInstallDir);
        if (!fullCurrentExe.StartsWith(installPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("当前程序路径与安装目录不一致，无法自动替换。");
        if (!File.Exists(fullCurrentExe))
            throw new FileNotFoundException("找不到当前程序文件，无法自动替换。", fullCurrentExe);
        if (!File.Exists(staged.ExecutablePath))
            throw new FileNotFoundException("找不到已校验的新版程序文件。", staged.ExecutablePath);
        if (DataLocation.CheckWritable(fullInstallDir) is { } problem)
            throw new UnauthorizedAccessException($"程序目录不可写（{problem}），请移到可写目录或手动下载覆盖。");

        var backupExe = fullCurrentExe + BackupExecutableSuffix;
        var pendingExe = fullCurrentExe + PendingExecutableSuffix;
        if (File.Exists(backupExe))
        {
            try { File.Delete(backupExe); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException("发现上一次更新残留的旧版本仍在运行，请先重启电脑或稍后再试。", ex);
            }
        }
        if (File.Exists(pendingExe))
        {
            try { File.Delete(pendingExe); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException("无法清理上一次未完成的更新临时文件，请稍后重试。", ex);
            }
        }

        // 第 1 步：在动原程序之前，先把新版复制到程序同目录（Suizhai.exe.new）；若磁盘满或跨盘失败，原程序毫发无损
        try
        {
            File.Copy(staged.ExecutablePath, pendingExe, overwrite: true);
        }
        catch
        {
            TryDeleteFile(pendingExe);
            throw;
        }

        // 第 2 步：两次瞬时同盘重命名（Suizhai.exe → .old，.new → Suizhai.exe）并拉起新实例
        var movedOld = false;
        var movedNew = false;
        try
        {
            File.Move(fullCurrentExe, backupExe);
            movedOld = true;
            File.Move(pendingExe, fullCurrentExe);
            movedNew = true;

            if (!launchNewInstance(fullCurrentExe))
                throw new InvalidOperationException("无法启动新版程序。");
        }
        catch (Exception ex)
        {
            TryDeleteFile(pendingExe);
            if (movedOld)
            {
                var restored = TryRollbackExecutable(fullCurrentExe, backupExe, movedNew);
                if (!restored)
                    throw new IOException($"更新启动失败且自动回滚未能完成，原程序已保留为 {Path.GetFileName(backupExe)}，请手动改回 {ExecutableName}。", ex);
            }
            throw;
        }

        // 第 3 步：尽力更新配套文档（使用说明、LICENSE 等），跳过主程序名，被打开占用也不影响更新成功
        foreach (var aux in staged.AuxiliaryFiles)
        {
            try
            {
                var name = Path.GetFileName(aux);
                if (!AllowedExtractedFiles.Contains(name) || string.Equals(name, ExecutableName, StringComparison.OrdinalIgnoreCase))
                    continue;
                File.Copy(aux, Path.Combine(fullInstallDir, name), overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // 同时清理暂存目录及其父级本次更新运行目录
        TryDeleteDirectory(staged.StageDirectory);
        if (Directory.GetParent(staged.StageDirectory) is { } parent && parent.Exists)
            TryDeleteDirectory(parent.FullName);
    }

    static bool TryRollbackExecutable(string currentExe, string backupExe, bool movedNew)
    {
        if (movedNew && File.Exists(currentExe))
        {
            try { File.Delete(currentExe); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 若杀软短暂占用刚放入的新文件导致无法删除，先改名挪开再还原旧版
                try
                {
                    var failedExe = currentExe + FailedExecutableSuffix;
                    TryDeleteFile(failedExe);
                    File.Move(currentExe, failedExe);
                }
                catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }
        }
        if (File.Exists(currentExe)) return false;
        if (!File.Exists(backupExe)) return false;
        try
        {
            File.Move(backupExe, currentExe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>清理程序目录里的 `.old`/`.new`/`.failed` 残留；返回 `.old` 是否已不存在。</summary>
    public static bool CleanupExecutableArtifacts(string installDirectory)
    {
        var oldExe = Path.Combine(installDirectory, ExecutableName + BackupExecutableSuffix);
        TryDeleteFile(oldExe);
        TryDeleteFile(Path.Combine(installDirectory, ExecutableName + PendingExecutableSuffix));
        TryDeleteFile(Path.Combine(installDirectory, ExecutableName + FailedExecutableSuffix));
        return !File.Exists(oldExe);
    }

    /// <summary>启动时清理上一次更新遗留的临时目录与残留镜像文件。</summary>
    public static void CleanupOldFiles(string installDirectory, string updatesDirectory, TimeSpan? minDirectoryAge = null)
    {
        CleanupExecutableArtifacts(installDirectory);
        if (!Directory.Exists(updatesDirectory)) return;
        if (minDirectoryAge is null)
        {
            TryDeleteDirectory(updatesDirectory);
            return;
        }
        var cutoff = DateTime.UtcNow - minDirectoryAge.Value;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(updatesDirectory))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(dir) < cutoff) TryDeleteDirectory(dir);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static void ExtractEntryLimited(ZipArchiveEntry entry, string targetPath, long maxBytes, CancellationToken cancellationToken)
    {
        if (entry.Length > maxBytes)
            throw new InvalidDataException($"更新包中的文件 {entry.Name} 超出安全体积上限，已中止解压。");
        using var source = entry.Open();
        using var dest = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"更新包中的文件 {entry.Name} 解压体积超出安全上限，已中止解压。");
            dest.Write(buffer, 0, read);
        }
    }

    static string? DetectSingleWrapperFolder(ZipArchive archive)
    {
        string? wrapper = null;
        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (normalized.Length == 0) continue;
            var slash = normalized.IndexOf('/');
            if (slash <= 0) return null; // 顶层已有文件，无统一包裹目录
            var prefix = normalized[..(slash + 1)];
            if (wrapper is null) wrapper = prefix;
            else if (!string.Equals(wrapper, prefix, StringComparison.OrdinalIgnoreCase)) return null;
        }
        return wrapper;
    }

    /// <summary>校验 Windows x64 PE 头部（MZ → e_lfanew → PE\0\0 → IMAGE_FILE_MACHINE_AMD64）。</summary>
    static bool HasValidX64PeHeader(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length < 64) return false;
        Span<byte> dos = stackalloc byte[64];
        if (fs.Read(dos) < 64 || dos[0] != (byte)'M' || dos[1] != (byte)'Z') return false;
        var peOffset = BinaryPrimitives.ReadInt32LittleEndian(dos[60..64]);
        if (peOffset < 64 || (long)peOffset + 6 > fs.Length) return false;
        fs.Position = peOffset;
        Span<byte> pe = stackalloc byte[6];
        if (fs.Read(pe) < 6) return false;
        return pe[0] == (byte)'P' && pe[1] == (byte)'E' && pe[2] == 0 && pe[3] == 0
            && BinaryPrimitives.ReadUInt16LittleEndian(pe[4..6]) == 0x8664;
    }

    static bool IsHex64(string s)
    {
        if (s.Length != 64) return false;
        foreach (var c in s)
        {
            var hex = c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');
            if (!hex) return false;
        }
        return true;
    }

    static string DirectoryPrefix(string dir) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar;

    static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    static bool GetBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.True;

    public static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
