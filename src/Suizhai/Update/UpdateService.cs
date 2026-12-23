using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using Suizhai.Core.Settings;
using Suizhai.Core.Update;

namespace Suizhai.Update;

/// <summary>
/// 随摘内置便携版更新服务：仅在用户主动操作时访问 GitHub Releases，
/// 严格校验 HTTPS 域名白名单与 SHA-256，支持响应/空闲超时、进度反馈、随时取消与安全原地替换重启。
/// </summary>
internal sealed class UpdateService
{
    public const string ReleasesPageUrl = "https://github.com/Bernkastel113/Suizhai/releases";
    public static readonly Uri LatestReleaseApiUri = new("https://api.github.com/repos/Bernkastel113/Suizhai/releases/latest");
    const int MaxRedirects = 5;
    static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(20);
    static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(30);
    static readonly TimeSpan IdleReadTimeout = TimeSpan.FromSeconds(60);

    static readonly HttpClient SharedClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = true,
        PooledConnectionLifetime = TimeSpan.FromMinutes(3),
        ConnectTimeout = TimeSpan.FromSeconds(15),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    readonly HttpClient _client;
    readonly Uri _latestReleaseUri;
    readonly AppVersion _currentVersion;
    readonly TimeSpan _idleReadTimeout;

    public UpdateService(
        HttpClient? client = null,
        Uri? latestReleaseUri = null,
        AppVersion? currentVersion = null,
        TimeSpan? idleReadTimeout = null)
    {
        _client = client ?? SharedClient;
        _latestReleaseUri = latestReleaseUri ?? LatestReleaseApiUri;
        _currentVersion = currentVersion ?? ReadCurrentVersion();
        _idleReadTimeout = idleReadTimeout ?? IdleReadTimeout;
    }

    public AppVersion CurrentVersion => _currentVersion;

    /// <summary>下载暂存放在系统临时目录，避免在用户便携 data/ 目录中产生数百 MB 临时文件。</summary>
    public static string DefaultUpdatesRoot => Path.Combine(Path.GetTempPath(), "Suizhai", "updates");

    public static AppVersion ReadCurrentVersion()
    {
        var info = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (AppVersion.TryParse(info, out var v)) return v;
        var asm = typeof(App).Assembly.GetName().Version;
        return asm is not null ? new AppVersion(asm.Major, asm.Minor, Math.Max(0, asm.Build)) : new AppVersion(0, 0, 0);
    }

    /// <summary>检查当前运行环境是否允许原地替换单文件便携版 Suizhai.exe（且程序目录可写）。</summary>
    public static bool CanSelfUpdate(out string? reason)
    {
#pragma warning disable IL3000 // 单文件打包后 Assembly.Location 恒为空，正是用于区分单文件便携版与普通开发构建
        var assemblyLocation = typeof(App).Assembly.Location;
#pragma warning restore IL3000
        return CanSelfUpdate(Environment.ProcessPath, AppContext.BaseDirectory, assemblyLocation, DataLocation.CheckWritable, out reason);
    }

    internal static bool CanSelfUpdate(
        string? processPath,
        string baseDirectory,
        string assemblyLocation,
        Func<string, string?> checkWritable,
        out string? reason)
    {
        if (string.IsNullOrEmpty(processPath) || !File.Exists(processPath))
        {
            reason = "无法定位当前程序路径，请前往 GitHub 下载页手动更新。";
            return false;
        }
        var fullExe = Path.GetFullPath(processPath);
        var exeDir = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(fullExe) ?? "");
        var fullBase = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));

        // 必须是真正的单文件自包含便携版（单文件下 Assembly.Location 为空且旁边没有 Suizhai.dll）
        var isSingleFile = string.IsNullOrEmpty(assemblyLocation) && !File.Exists(Path.Combine(fullBase, "Suizhai.dll"));
        if (!isSingleFile
            || !string.Equals(Path.GetFileName(fullExe), UpdatePackage.ExecutableName, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(exeDir, fullBase, StringComparison.OrdinalIgnoreCase))
        {
            reason = "当前为非单文件便携运行环境，请前往 GitHub 下载页手动获取新版。";
            return false;
        }
        if (checkWritable(fullBase) is { } problem)
        {
            reason = $"程序目录没有写入权限（{problem}），无法原地更新；请移到可写目录或前往 GitHub 下载页手动替换。";
            return false;
        }
        reason = null;
        return true;
    }

    /// <summary>请求 GitHub Releases 获取最新正式版本并与当前版本比较。</summary>
    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(MetadataTimeout);
        var token = timeoutCts.Token;

        using var response = await SendAllowedAsync(_latestReleaseUri, acceptGitHubJson: true, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(response.StatusCode switch
            {
                HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests => "GitHub 接口访问次数受限，请稍后再试，或直接前往下载页。",
                HttpStatusCode.NotFound => "仓库尚未发布正式版本。",
                _ => $"检查更新失败（HTTP {(int)response.StatusCode}）。",
            }, inner: null, response.StatusCode);
        }

        var jsonBytes = await ReadLimitedBytesAsync(response.Content, UpdatePackage.MaxReleaseJsonBytes, token).ConfigureAwait(false);
        var json = Encoding.UTF8.GetString(jsonBytes);
        var latest = UpdatePackage.ParseReleaseJson(json);
        var hasUpdate = latest is not null && latest.Version > _currentVersion;
        return new UpdateCheckResult(_currentVersion, latest, hasUpdate);
    }

    /// <summary>下载 SHA256SUMS.txt 与更新 ZIP，流式报告进度，完成 SHA-256 校验与白名单解压。</summary>
    public async Task<StagedUpdate> DownloadAndStageAsync(
        ReleaseInfo release,
        string updatesRoot,
        IProgress<UpdateProgress>? progress,
        CancellationToken ct)
    {
        var runDir = Path.Combine(updatesRoot, $"v{release.Version}-{Guid.NewGuid():N}");
        var zipPath = Path.Combine(runDir, Path.GetFileName(release.ZipFileName));
        var stageDir = Path.Combine(runDir, "staged");
        Directory.CreateDirectory(runDir);
        try
        {
            progress?.Report(new UpdateProgress("正在获取校验清单…", 0, null));
            string checksumsText;
            using (var sumTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                sumTimeout.CancelAfter(HeaderTimeout);
                using var sumResp = await SendAllowedAsync(release.ChecksumsUrl, acceptGitHubJson: false, sumTimeout.Token).ConfigureAwait(false);
                EnsureDownloadSuccess(sumResp, "校验清单");
                var sumBytes = await ReadLimitedBytesAsync(sumResp.Content, UpdatePackage.MaxChecksumsBytes, sumTimeout.Token).ConfigureAwait(false);
                checksumsText = Encoding.UTF8.GetString(sumBytes);
            }

            progress?.Report(new UpdateProgress("正在连接下载服务器…", 0, release.ZipSize > 0 ? release.ZipSize : null));
            HttpResponseMessage zipResp;
            using (var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                headerTimeout.CancelAfter(HeaderTimeout);
                zipResp = await SendAllowedAsync(release.ZipUrl, acceptGitHubJson: false, headerTimeout.Token).ConfigureAwait(false);
            }

            using (zipResp)
            {
                EnsureDownloadSuccess(zipResp, "更新包");
                var total = zipResp.Content.Headers.ContentLength ?? (release.ZipSize > 0 ? release.ZipSize : (long?)null);
                if (total is > UpdatePackage.MaxZipBytes)
                    throw new InvalidDataException("更新包体积超出安全上限，已中止下载。");

                await using var netStream = await zipResp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fileStream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                var buffer = new byte[81920];
                long received = 0;
                var lastReportTick = 0L;
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                while (true)
                {
                    readTimeout.CancelAfter(_idleReadTimeout);
                    var read = await netStream.ReadAsync(buffer.AsMemory(0, buffer.Length), readTimeout.Token).ConfigureAwait(false);
                    if (read <= 0) break;

                    received += read;
                    if (received > UpdatePackage.MaxZipBytes)
                        throw new InvalidDataException("更新包体积超出安全上限，已中止下载。");
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

                    var now = Environment.TickCount64;
                    if (now - lastReportTick >= 100 || (total is > 0 && received >= total.Value))
                    {
                        lastReportTick = now;
                        progress?.Report(new UpdateProgress("正在下载更新包…", received, total));
                    }
                }
                progress?.Report(new UpdateProgress("正在下载更新包…", received, total ?? received));
            }

            ct.ThrowIfCancellationRequested();
            progress?.Report(new UpdateProgress("正在校验 SHA-256 并解压更新包…", 0, null));
            var staged = await Task.Run(() => UpdatePackage.VerifyAndStageZip(zipPath, checksumsText, release.ZipFileName, stageDir, ct), ct)
                .ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            UpdatePackage.TryDeleteFile(zipPath);
            return staged;
        }
        catch
        {
            UpdatePackage.TryDeleteDirectory(runDir);
            throw;
        }
    }

    /// <summary>原地替换便携版程序并拉起新实例（失败自动回滚）。</summary>
    public static void ApplyAndLaunch(StagedUpdate staged, IReadOnlyList<string> relaunchArgs)
    {
        var currentExe = Environment.ProcessPath
            ?? throw new InvalidOperationException("无法定位当前程序路径。");
        UpdatePackage.ApplyStagedUpdate(staged, AppContext.BaseDirectory, currentExe, newExePath =>
        {
            var psi = new ProcessStartInfo(newExePath)
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            foreach (var arg in relaunchArgs) psi.ArgumentList.Add(arg);
            using var started = Process.Start(psi);
            return started is not null;
        });
    }

    async Task<HttpResponseMessage> SendAllowedAsync(Uri uri, bool acceptGitHubJson, CancellationToken ct)
    {
        var current = uri;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!UpdatePackage.IsAllowedUri(current))
                throw new InvalidDataException("更新请求指向了不受信任的地址，已中止。");

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Suizhai", _currentVersion.ToString()));
            if (acceptGitHubJson && string.Equals(current.Host, "api.github.com", StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            }

            var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (IsRedirect(response.StatusCode) && response.Headers.Location is { } location)
            {
                var ok = Uri.TryCreate(current, location, out var next);
                response.Dispose();
                if (!ok || next is null)
                    throw new InvalidDataException("下载重定向地址无效，已中止。");
                if (hop == MaxRedirects)
                    throw new InvalidDataException("下载重定向次数过多，已中止。");
                current = next;
                continue;
            }
            return response;
        }
        throw new InvalidDataException("下载重定向次数过多，已中止。");
    }

    static bool IsRedirect(HttpStatusCode code) => code is
        HttpStatusCode.MovedPermanently or
        HttpStatusCode.Found or
        HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or
        HttpStatusCode.PermanentRedirect;

    static void EnsureDownloadSuccess(HttpResponseMessage response, string label)
    {
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"下载{label}失败（HTTP {(int)response.StatusCode}）。", inner: null, response.StatusCode);
    }

    static async Task<byte[]> ReadLimitedBytesAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength is > 0 && content.Headers.ContentLength > maxBytes)
            throw new InvalidDataException("服务器返回的数据超过安全上限，已中止读取。");
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > maxBytes)
                throw new InvalidDataException("服务器返回的数据超过安全上限，已中止读取。");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }
}
