# 生成便携版到 dist\随摘\，并可生成用于 GitHub Releases 的分发压缩包与 SHA-256 校验文件。
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools\publish.ps1
#   powershell -ExecutionPolicy Bypass -File tools\publish.ps1 -PackZip
#   powershell -ExecutionPolicy Bypass -File tools\publish.ps1 -SkipUpdateDist -PackZip
# 不压缩单文件：体积较大，但每个进程不必把程序集解压到内存，常驻时内存占用约为压缩版的四成。
# 先发布到 artifacts\publish，再只替换 dist\随摘 里的程序文件，旁边的 data 文件夹（你的数据）保持不动。
param(
    [switch]$SkipUpdateDist,
    [switch]$PackZip
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. "$root\env.ps1"
$stage = Join-Path $root 'artifacts\publish'
$out = Join-Path $root 'dist\随摘'

[xml]$csproj = Get-Content (Join-Path $root 'src\Suizhai\Suizhai.csproj') -Encoding UTF8
$version = ($csproj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if ([string]::IsNullOrWhiteSpace($version)) { $version = '0.0.0' }

dotnet test "$root\Suizhai.sln"
if ($LASTEXITCODE -ne 0) { throw '单元测试未通过，已停止打包。' }

if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
dotnet publish "$root\src\Suizhai" -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=false `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishReadyToRun=true -p:DebugType=none `
    -o $stage
if ($LASTEXITCODE -ne 0) { throw '发布失败。' }

if (-not $SkipUpdateDist) {
    New-Item -ItemType Directory -Force $out | Out-Null
    try {
        Copy-Item "$stage\Suizhai.exe" $out -Force -ErrorAction Stop
    } catch {
        throw "无法替换 $out\Suizhai.exe：随摘可能正在运行。请先在托盘图标上右键选择「退出」，再重新运行本脚本。新版本已生成在 $stage。"
    }
    Copy-Item "$root\使用说明.md" $out -Force
    if (Test-Path "$root\LICENSE") { Copy-Item "$root\LICENSE" $out -Force }
    if (Test-Path "$root\THIRD-PARTY-NOTICES.md") { Copy-Item "$root\THIRD-PARTY-NOTICES.md" $out -Force }
    "已生成：$out（data 文件夹未改动）"
}

if ($PackZip) {
    $releaseDir = Join-Path $root 'artifacts\release'
    $bundleRoot = Join-Path $releaseDir 'bundle'
    $bundleDir = Join-Path $bundleRoot '随摘'
    if (Test-Path $releaseDir) { Remove-Item -Recurse -Force $releaseDir }
    New-Item -ItemType Directory -Force $bundleDir | Out-Null

    Copy-Item "$stage\Suizhai.exe" $bundleDir -Force
    Copy-Item "$root\使用说明.md" $bundleDir -Force
    if (Test-Path "$root\LICENSE") { Copy-Item "$root\LICENSE" $bundleDir -Force }
    if (Test-Path "$root\THIRD-PARTY-NOTICES.md") { Copy-Item "$root\THIRD-PARTY-NOTICES.md" $bundleDir -Force }

    $zipName = "Suizhai-v$version-win-x64.zip"
    $zipPath = Join-Path $releaseDir $zipName
    Compress-Archive -Path $bundleDir -DestinationPath $zipPath -CompressionLevel Optimal -Force

    $exeHash = (Get-FileHash "$stage\Suizhai.exe" -Algorithm SHA256).Hash.ToLowerInvariant()
    $zipHash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksums = @(
        "$zipHash  $zipName"
        "$exeHash  Suizhai.exe"
    )
    Set-Content -Path (Join-Path $releaseDir 'SHA256SUMS.txt') -Value $checksums -Encoding ASCII
    Remove-Item -Recurse -Force $bundleRoot
    "已生成发布包：$zipPath"
    "校验文件：$(Join-Path $releaseDir 'SHA256SUMS.txt')"
}
