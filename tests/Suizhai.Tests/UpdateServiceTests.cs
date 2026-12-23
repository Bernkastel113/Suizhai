using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Suizhai.Core.Update;
using Suizhai.Startup;
using Suizhai.Update;

namespace Suizhai.Tests;

public sealed class UpdateServiceTests : IDisposable
{
    readonly string _tempDir;

    public UpdateServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "suizhai-updatesvc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    static byte[] BuildZipBytes(byte[] exeBytes)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("随摘/Suizhai.exe");
            using var s = entry.Open();
            s.Write(exeBytes, 0, exeBytes.Length);
        }
        return ms.ToArray();
    }

    static byte[] FakePe(string tag)
    {
        var buf = new byte[192];
        buf[0] = (byte)'M';
        buf[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(60, 4), 128);
        buf[128] = (byte)'P';
        buf[129] = (byte)'E';
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(132, 2), 0x8664);
        var b = Encoding.UTF8.GetBytes(tag);
        Array.Copy(b, 0, buf, 140, Math.Min(b.Length, buf.Length - 140));
        return buf;
    }

    static ReleaseInfo SampleRelease() => new(
        new AppVersion(2, 3, 0),
        "v2.3.0",
        "新增内置版本更新",
        new Uri("https://github.com/Bernkastel113/Suizhai/releases/tag/v2.3.0"),
        new Uri("https://github.com/Bernkastel113/Suizhai/releases/download/v2.3.0/Suizhai-v2.3.0-win-x64.zip"),
        "Suizhai-v2.3.0-win-x64.zip",
        1024,
        new Uri("https://github.com/Bernkastel113/Suizhai/releases/download/v2.3.0/SHA256SUMS.txt"),
        null);

    [Fact]
    public async Task CheckForUpdates_and_DownloadAndStage_follows_allowed_github_redirect_reports_progress_and_verifies_sha256()
    {
        var exeBytes = FakePe("v2.3.0-release");
        var zipBytes = BuildZipBytes(exeBytes);
        var zipHash = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var exeHash = Convert.ToHexString(SHA256.HashData(exeBytes)).ToLowerInvariant();
        var checksums = $"{zipHash}  Suizhai-v2.3.0-win-x64.zip\n{exeHash}  Suizhai.exe\n";

        const string releaseJson = """
        {
          "tag_name": "v2.3.0",
          "draft": false,
          "prerelease": false,
          "html_url": "https://github.com/Bernkastel113/Suizhai/releases/tag/v2.3.0",
          "body": "新特性：内置更新器",
          "assets": [
            {
              "name": "Suizhai-v2.3.0-win-x64.zip",
              "size": 1024,
              "browser_download_url": "https://github.com/Bernkastel113/Suizhai/releases/download/v2.3.0/Suizhai-v2.3.0-win-x64.zip"
            },
            {
              "name": "SHA256SUMS.txt",
              "size": 180,
              "browser_download_url": "https://github.com/Bernkastel113/Suizhai/releases/download/v2.3.0/SHA256SUMS.txt"
            }
          ]
        }
        """;

        using var client = new HttpClient(new StubHandler((req, _) =>
        {
            Assert.NotEmpty(req.Headers.UserAgent);
            var url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("/releases/latest"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releaseJson, Encoding.UTF8, "application/json") });
            if (url.EndsWith("SHA256SUMS.txt"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(checksums, Encoding.UTF8, "text/plain") });
            if (url.StartsWith("https://github.com/") && url.EndsWith(".zip"))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://objects.githubusercontent.com/github-production-release-asset/Suizhai-v2.3.0-win-x64.zip");
                return Task.FromResult(redirect);
            }
            if (url.StartsWith("https://objects.githubusercontent.com/"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) });

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }));

        var service = new UpdateService(client, currentVersion: new AppVersion(2, 2, 1));
        var check = await service.CheckForUpdatesAsync(CancellationToken.None);
        Assert.True(check.HasUpdate);
        Assert.NotNull(check.Latest);
        Assert.Equal(new AppVersion(2, 3, 0), check.Latest.Version);

        var reportedStages = new List<string>();
        var progress = new SyncProgress(p => reportedStages.Add(p.Stage));
        var updatesRoot = Path.Combine(_tempDir, "updates");
        var staged = await service.DownloadAndStageAsync(check.Latest, updatesRoot, progress, CancellationToken.None);

        Assert.True(File.Exists(staged.ExecutablePath));
        Assert.Equal(exeBytes, File.ReadAllBytes(staged.ExecutablePath));
        // 解压完成后原始 ZIP 已自动删除
        var runDir = Directory.GetParent(staged.StageDirectory)!.FullName;
        Assert.False(File.Exists(Path.Combine(runDir, check.Latest.ZipFileName)));
        Assert.Contains(reportedStages, s => s.Contains("下载"));
        Assert.Contains(reportedStages, s => s.Contains("校验"));

        var upToDate = new UpdateService(client, currentVersion: new AppVersion(2, 3, 0));
        var checkSame = await upToDate.CheckForUpdatesAsync(CancellationToken.None);
        Assert.False(checkSame.HasUpdate);
    }

    sealed class SyncProgress(Action<UpdateProgress> onReport) : IProgress<UpdateProgress>
    {
        public void Report(UpdateProgress value) => onReport(value);
    }

    [Fact]
    public async Task DownloadAndStage_blocks_untrusted_redirect_http_downgrade_and_redirect_loops()
    {
        var release = SampleRelease();

        // 1. 重定向到非 GitHub 域名
        using (var client = new HttpClient(new StubHandler((_, _) =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://evil.example.com/malicious.zip");
            return Task.FromResult(redirect);
        })))
        {
            var service = new UpdateService(client, currentVersion: new AppVersion(2, 2, 1));
            var dir = Path.Combine(_tempDir, "u-untrusted");
            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAndStageAsync(release, dir, null, CancellationToken.None));
            Assert.Empty(Directory.GetDirectories(dir));
        }

        // 2. 重定向降级为明文 HTTP
        using (var client = new HttpClient(new StubHandler((_, _) =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("http://objects.githubusercontent.com/downgrade.zip");
            return Task.FromResult(redirect);
        })))
        {
            var service = new UpdateService(client, currentVersion: new AppVersion(2, 2, 1));
            var dir = Path.Combine(_tempDir, "u-http");
            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAndStageAsync(release, dir, null, CancellationToken.None));
            Assert.Empty(Directory.GetDirectories(dir));
        }

        // 3. 超过最大重定向次数
        using (var client = new HttpClient(new StubHandler((req, _) =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = req.RequestUri;
            return Task.FromResult(redirect);
        })))
        {
            var service = new UpdateService(client, currentVersion: new AppVersion(2, 2, 1));
            var dir = Path.Combine(_tempDir, "u-loop");
            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAndStageAsync(release, dir, null, CancellationToken.None));
            Assert.Empty(Directory.GetDirectories(dir));
        }
    }

    [Fact]
    public async Task CheckForUpdates_maps_rate_limit_and_Download_enforces_idle_timeout()
    {
        using (var rateLimited = new HttpClient(new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)))))
        {
            var svc = new UpdateService(rateLimited, currentVersion: new AppVersion(2, 2, 1));
            var ex = await Assert.ThrowsAsync<HttpRequestException>(() => svc.CheckForUpdatesAsync(CancellationToken.None));
            Assert.Contains("受限", ex.Message);
        }

        // 模拟下载流卡死超过空闲超时时间：必须触发 OperationCanceledException 并清理临时目录
        var release = SampleRelease();
        using (var stalled = new HttpClient(new StubHandler((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri.EndsWith("SHA256SUMS.txt"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{new string('0', 64)}  {release.ZipFileName}\n") });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new HangingStream()) });
        })))
        {
            var svc = new UpdateService(stalled, currentVersion: new AppVersion(2, 2, 1), idleReadTimeout: TimeSpan.FromMilliseconds(120));
            var dir = Path.Combine(_tempDir, "u-timeout");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => svc.DownloadAndStageAsync(release, dir, null, CancellationToken.None));
            Assert.Empty(Directory.GetDirectories(dir));
        }
    }

    sealed class HangingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void CanSelfUpdate_requires_true_single_file_portable_in_writable_directory()
    {
        var dir = Path.Combine(_tempDir, "portable");
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, "Suizhai.exe");
        File.WriteAllBytes(exe, FakePe("portable"));

        // 单文件（Assembly.Location 为空、无旁路 Suizhai.dll、可写目录）：允许
        Assert.True(UpdateService.CanSelfUpdate(exe, dir, assemblyLocation: "", _ => null, out var reason));
        Assert.Null(reason);

        // 非单文件（dotnet run / 开发构建有 Assembly.Location）：拒绝
        Assert.False(UpdateService.CanSelfUpdate(exe, dir, assemblyLocation: Path.Combine(dir, "Suizhai.dll"), _ => null, out reason));
        Assert.NotNull(reason);

        // 旁边存在 Suizhai.dll（框架依赖/未打包为单文件）：拒绝
        var dll = Path.Combine(dir, "Suizhai.dll");
        File.WriteAllText(dll, "dll");
        Assert.False(UpdateService.CanSelfUpdate(exe, dir, assemblyLocation: "", _ => null, out _));
        File.Delete(dll);

        // 只读目录（如 Program Files）：拒绝
        Assert.False(UpdateService.CanSelfUpdate(exe, dir, assemblyLocation: "", _ => "没有写入权限", out reason));
        Assert.Contains("没有写入权限", reason);
    }

    [Fact]
    public void SingleInstance_TryAcquireAfterWait_succeeds_for_exited_pid()
    {
        // 传入一个已退出或不存在的 PID 时应能正常拿到单实例锁并及时释放
        using var acquired = SingleInstance.TryAcquireAfterWait(waitPid: int.MaxValue, waitProcessMs: 200, acquireRetryMs: 200);
        Assert.NotNull(acquired);
    }
}
