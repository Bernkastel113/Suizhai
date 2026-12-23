using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Suizhai.Core.Update;

namespace Suizhai.Core.Tests;

public sealed class UpdatePackageTests : IDisposable
{
    readonly string _tempDir;

    public UpdatePackageTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "suizhai-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    /// <summary>构造最小合法 Windows x64 PE 头（MZ → e_lfanew → PE\0\0 → 0x8664）。</summary>
    static byte[] FakePeBytes(string marker)
    {
        var payload = new byte[192];
        payload[0] = (byte)'M';
        payload[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(60, 4), 128);
        payload[128] = (byte)'P';
        payload[129] = (byte)'E';
        payload[130] = 0;
        payload[131] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(132, 2), 0x8664);
        var bytes = Encoding.UTF8.GetBytes(marker);
        Array.Copy(bytes, 0, payload, 140, Math.Min(bytes.Length, payload.Length - 140));
        return payload;
    }

    static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    string CreateReleaseZip(string zipName, IEnumerable<(string Name, byte[] Content)> entries)
    {
        var zipPath = Path.Combine(_tempDir, zipName);
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var s = entry.Open();
            s.Write(content, 0, content.Length);
        }
        return zipPath;
    }

    [Fact]
    public void AppVersion_parses_valid_semver_rejects_malformed_and_aligns_hash_with_equality()
    {
        Assert.True(AppVersion.TryParse("v2.3.0+abc123", out var v230));
        Assert.True(AppVersion.TryParse("2.3.0-beta.1", out var beta1));
        Assert.True(AppVersion.TryParse("2.3.0-beta.01", out var beta01));
        Assert.True(AppVersion.TryParse("2.3.0-beta.2", out var beta2));
        Assert.True(AppVersion.TryParse("2.2.1", out var v221));

        Assert.True(v230 > v221);
        Assert.True(v230 > beta2);
        Assert.True(beta2 > beta1);
        Assert.Equal(beta1, beta01);
        Assert.Equal(beta1.GetHashCode(), beta01.GetHashCode());
        Assert.Equal("2.3.0", v230.ToString());

        Assert.False(AppVersion.TryParse("not-a-version", out _));
        Assert.False(AppVersion.TryParse("2.3.0-", out _));
        Assert.False(AppVersion.TryParse("2.3.0-beta..1", out _));
        Assert.False(AppVersion.TryParse("2.3.0-beta 1", out _));
        Assert.False(AppVersion.TryParse("2.3.0-beta/1", out _));
    }

    [Fact]
    public void IsAllowedUri_enforces_https_default_port_and_tight_github_host_allowlist()
    {
        Assert.True(UpdatePackage.IsAllowedUri(new Uri("https://api.github.com/repos/Bernkastel113/Suizhai/releases/latest")));
        Assert.True(UpdatePackage.IsAllowedUri(new Uri("https://github.com/Bernkastel113/Suizhai/releases/download/v2.3.0/Suizhai-v2.3.0-win-x64.zip")));
        Assert.True(UpdatePackage.IsAllowedUri(new Uri("https://objects.githubusercontent.com/github-production-release-asset/foo")));
        Assert.True(UpdatePackage.IsAllowedUri(new Uri("https://release-assets.githubusercontent.com/foo")));

        Assert.False(UpdatePackage.IsAllowedUri(new Uri("http://github.com/Bernkastel113/Suizhai")));
        Assert.False(UpdatePackage.IsAllowedUri(new Uri("https://github.com:8443/Bernkastel113/Suizhai")));
        Assert.False(UpdatePackage.IsAllowedUri(new Uri("https://raw.githubusercontent.com/attacker/repo/main/Suizhai.zip")));
        Assert.False(UpdatePackage.IsAllowedUri(new Uri("https://evil.example.com/Suizhai.zip")));
        Assert.False(UpdatePackage.IsAllowedUri(new Uri("https://user:pass@github.com/Bernkastel113/Suizhai")));
    }

    [Fact]
    public void ParseReleaseJson_scopes_to_repo_prefers_exact_zip_and_skips_draft_or_prerelease()
    {
        const string validJson = """
        {
          "tag_name": "v2.3.0",
          "draft": false,
          "prerelease": false,
          "html_url": "https://github.com/Bernkastel113/Suizhai/releases/tag/v2.3.0",
          "published_at": "2026-12-23T10:00:00Z",
          "body": "### 新增\r\n- 内置更新器",
          "assets": [
            {
              "name": "Suizhai-v2.3.0-win-x64.zip",
              "size": 123456789,
              "browser_download_url": "https://github.com/Bernkastel113/Suizhai/releases/download/v2.3.0/Suizhai-v2.3.0-win-x64.zip"
            },
            {
              "name": "Suizhai-extra-win-x64.zip",
              "size": 999,
              "browser_download_url": "https://github.com/Bernkastel113/Suizhai/releases/download/v2.3.0/Suizhai-extra-win-x64.zip"
            },
            {
              "name": "SHA256SUMS.txt",
              "size": 180,
              "browser_download_url": "https://github.com/Bernkastel113/Suizhai/releases/download/v2.3.0/SHA256SUMS.txt"
            }
          ]
        }
        """;

        var info = UpdatePackage.ParseReleaseJson(validJson);
        Assert.NotNull(info);
        Assert.Equal(new AppVersion(2, 3, 0), info.Version);
        Assert.Equal("Suizhai-v2.3.0-win-x64.zip", info.ZipFileName);
        Assert.Equal(123456789, info.ZipSize);
        Assert.Equal("### 新增\n- 内置更新器", info.ReleaseNotes);

        Assert.Null(UpdatePackage.ParseReleaseJson(validJson.Replace("\"prerelease\": false", "\"prerelease\": true")));
        Assert.Null(UpdatePackage.ParseReleaseJson(validJson.Replace("\"draft\": false", "\"draft\": true")));
        Assert.Null(UpdatePackage.ParseReleaseJson(validJson.Replace("SHA256SUMS.txt", "other.txt")));
        Assert.Null(UpdatePackage.ParseReleaseJson(validJson.Replace("Bernkastel113/Suizhai", "other/repo")));
    }

    [Fact]
    public void VerifyAndStageZip_verifies_hashes_handles_backslash_and_root_zips_and_ignores_data()
    {
        var exeBytes = FakePeBytes("v2.3.0-binary");
        var docBytes = Encoding.UTF8.GetBytes("# 使用说明 v2.3.0");
        var zipName = "Suizhai-v2.3.0-win-x64.zip";
        // PowerShell 5.1 Compress-Archive 产生的反斜杠路径同样兼容
        var zipPath = CreateReleaseZip(zipName,
        [
            ("随摘\\Suizhai.exe", exeBytes),
            ("随摘\\使用说明.md", docBytes),
            ("随摘\\data\\suizhai.db", Encoding.UTF8.GetBytes("must-never-extract")),
            ("随摘\\random.dll", Encoding.UTF8.GetBytes("not-whitelisted")),
        ]);

        var zipHash = UpdatePackage.ComputeSha256Hex(zipPath);
        var exeHash = Sha256Hex(exeBytes);
        var checksums = $"{zipHash}  {zipName}\n{exeHash}  Suizhai.exe\n";

        var stageDir = Path.Combine(_tempDir, "staged");
        var staged = UpdatePackage.VerifyAndStageZip(zipPath, checksums, zipName, stageDir);

        Assert.True(File.Exists(staged.ExecutablePath));
        Assert.Equal(exeBytes, File.ReadAllBytes(staged.ExecutablePath));
        Assert.Single(staged.AuxiliaryFiles);
        Assert.Equal("使用说明.md", Path.GetFileName(staged.AuxiliaryFiles[0]));
        Assert.False(Directory.Exists(Path.Combine(stageDir, "data")));
        Assert.False(File.Exists(Path.Combine(stageDir, "random.dll")));

        // 无外层包裹目录的 ZIP 同样兼容
        var flatZip = CreateReleaseZip("flat.zip", [("Suizhai.exe", exeBytes)]);
        var flatHash = UpdatePackage.ComputeSha256Hex(flatZip);
        var flatStaged = UpdatePackage.VerifyAndStageZip(flatZip, $"{flatHash}  flat.zip\n", "flat.zip", Path.Combine(_tempDir, "staged-flat"));
        Assert.True(File.Exists(flatStaged.ExecutablePath));
    }

    [Fact]
    public void VerifyAndStageZip_rejects_hash_mismatch_bad_pe_duplicates_zip_slip_oversized_doc_and_cancellation()
    {
        var exeBytes = FakePeBytes("v2.3.0");
        var zipName = "Suizhai-v2.3.0-win-x64.zip";
        var zipPath = CreateReleaseZip(zipName, [("随摘/Suizhai.exe", exeBytes)]);
        var goodZipHash = UpdatePackage.ComputeSha256Hex(zipPath);

        // 1. ZIP 哈希不匹配
        var s1 = Path.Combine(_tempDir, "s1");
        Assert.Throws<InvalidDataException>(() =>
            UpdatePackage.VerifyAndStageZip(zipPath, $"{new string('a', 64)}  {zipName}\n", zipName, s1));
        Assert.False(Directory.Exists(s1));

        // 2. 内部 Suizhai.exe 哈希不匹配
        var s2 = Path.Combine(_tempDir, "s2");
        Assert.Throws<InvalidDataException>(() =>
            UpdatePackage.VerifyAndStageZip(zipPath, $"{goodZipHash}  {zipName}\n{new string('b', 64)}  Suizhai.exe\n", zipName, s2));
        Assert.False(Directory.Exists(s2));

        // 3. 路径穿越
        var slipZip = CreateReleaseZip("slip.zip", [("../evil.exe", exeBytes), ("Suizhai.exe", exeBytes)]);
        var slipHash = UpdatePackage.ComputeSha256Hex(slipZip);
        Assert.Throws<InvalidDataException>(() =>
            UpdatePackage.VerifyAndStageZip(slipZip, $"{slipHash}  slip.zip\n", "slip.zip", Path.Combine(_tempDir, "s3")));

        // 4. 重复白名单条目
        var dupZip = CreateReleaseZip("dup.zip", [("随摘/Suizhai.exe", exeBytes), ("随摘/Suizhai.exe", exeBytes)]);
        var dupHash = UpdatePackage.ComputeSha256Hex(dupZip);
        Assert.Throws<InvalidDataException>(() =>
            UpdatePackage.VerifyAndStageZip(dupZip, $"{dupHash}  dup.zip\n", "dup.zip", Path.Combine(_tempDir, "s4")));

        // 5. 非法 PE 头（非 x64 PE）
        var badPeZip = CreateReleaseZip("badpe.zip", [("Suizhai.exe", Encoding.UTF8.GetBytes("MZ-not-a-valid-x64-pe-file-payload-padding-123456789012345678901234567890"))]);
        var badPeHash = UpdatePackage.ComputeSha256Hex(badPeZip);
        Assert.Throws<InvalidDataException>(() =>
            UpdatePackage.VerifyAndStageZip(badPeZip, $"{badPeHash}  badpe.zip\n", "badpe.zip", Path.Combine(_tempDir, "s5")));

        // 6. 超过 4 MB 上限的辅助文档（防 Zip Bomb）
        var hugeDoc = new byte[UpdatePackage.MaxAuxiliaryFileBytes + 1024];
        var bombZip = CreateReleaseZip("bomb.zip", [("随摘/Suizhai.exe", exeBytes), ("随摘/LICENSE", hugeDoc)]);
        var bombHash = UpdatePackage.ComputeSha256Hex(bombZip);
        Assert.Throws<InvalidDataException>(() =>
            UpdatePackage.VerifyAndStageZip(bombZip, $"{bombHash}  bomb.zip\n", "bomb.zip", Path.Combine(_tempDir, "s6")));

        // 7. 取消令牌立即生效
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            UpdatePackage.VerifyAndStageZip(zipPath, $"{goodZipHash}  {zipName}\n", zipName, Path.Combine(_tempDir, "s7"), cts.Token));
    }

    [Fact]
    public void ApplyStagedUpdate_swaps_via_same_dir_pending_file_preserves_data_and_rolls_back_on_launch_error()
    {
        var installDir = Path.Combine(_tempDir, "install");
        var dataDir = Path.Combine(installDir, "data");
        Directory.CreateDirectory(dataDir);
        var userDb = Path.Combine(dataDir, "suizhai.db");
        File.WriteAllText(userDb, "precious-user-data");

        var currentExe = Path.Combine(installDir, "Suizhai.exe");
        var oldBytes = FakePeBytes("v2.2.1-old");
        var newBytes = FakePeBytes("v2.3.0-new");
        File.WriteAllBytes(currentExe, oldBytes);

        // 1. 拉起返回 false 与抛出异常时均自动回滚
        var failRun = Path.Combine(_tempDir, "run-fail");
        var failStage = Path.Combine(failRun, "staged");
        Directory.CreateDirectory(failStage);
        var failExe = Path.Combine(failStage, "Suizhai.exe");
        File.WriteAllBytes(failExe, newBytes);
        var failStaged = new StagedUpdate(failStage, failExe, []);

        Assert.Throws<InvalidOperationException>(() =>
            UpdatePackage.ApplyStagedUpdate(failStaged, installDir, currentExe, _ => false));
        Assert.Equal(oldBytes, File.ReadAllBytes(currentExe));
        Assert.False(File.Exists(currentExe + ".old"));
        Assert.False(File.Exists(currentExe + ".new"));

        Assert.Throws<IOException>(() =>
            UpdatePackage.ApplyStagedUpdate(failStaged, installDir, currentExe, _ => throw new IOException("launch blocked")));
        Assert.Equal(oldBytes, File.ReadAllBytes(currentExe));
        Assert.False(File.Exists(currentExe + ".old"));

        // 2. 正常替换 + 配套文档更新（忽略 AuxiliaryFiles 中的 Suizhai.exe）+ 清理整个 runDir 与 .old
        var okRun = Path.Combine(_tempDir, "run-ok");
        var okStage = Path.Combine(okRun, "staged");
        Directory.CreateDirectory(okStage);
        var okExe = Path.Combine(okStage, "Suizhai.exe");
        var okDoc = Path.Combine(okStage, "使用说明.md");
        File.WriteAllBytes(okExe, newBytes);
        File.WriteAllText(okDoc, "new manual");
        var okStaged = new StagedUpdate(okStage, okExe, [okDoc, okExe]);

        string? launchedPath = null;
        UpdatePackage.ApplyStagedUpdate(okStaged, installDir, currentExe, p => { launchedPath = p; return true; });

        Assert.Equal(Path.GetFullPath(currentExe), launchedPath);
        Assert.Equal(newBytes, File.ReadAllBytes(currentExe));
        Assert.True(File.Exists(currentExe + ".old"));
        Assert.False(File.Exists(currentExe + ".new"));
        Assert.Equal("new manual", File.ReadAllText(Path.Combine(installDir, "使用说明.md")));
        Assert.Equal("precious-user-data", File.ReadAllText(userDb));
        Assert.False(Directory.Exists(okRun));

        Assert.True(UpdatePackage.CleanupExecutableArtifacts(installDir));
        Assert.False(File.Exists(currentExe + ".old"));
    }
}
