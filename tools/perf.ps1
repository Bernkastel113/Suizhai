# 性能回归（方案第四节"性能底线"）：生成 1 万条测试数据，量数据层查询和摘录库界面的耗时、内存。
# 用法：powershell -ExecutionPolicy Bypass -File tools\perf.ps1 [-Count 10000] [-Data 测试数据文件夹]
# 只用单独的测试数据文件夹，不碰你的 data。界面部分用 -p:PerfBuild=true 编出的正式版来量。
param([int]$Count = 10000, [string]$Data = "")
$root = Split-Path $PSScriptRoot -Parent
. "$root\env.ps1"
if ($Data -eq "") { $Data = Join-Path $root "artifacts\perf\data-$Count" }
$out = Join-Path $root "artifacts\perf\app"

if (-not (Test-Path (Join-Path $Data "suizhai.db"))) {
    "生成 $Count 条测试数据到 $Data ..."
    dotnet run -c Release --project "$root\tools\perf" -- seed $Data $Count
    if ($LASTEXITCODE -ne 0) { throw "生成测试数据失败。" }
}

"`n== 数据层 =="
dotnet run -c Release --project "$root\tools\perf" -- bench $Data
if ($LASTEXITCODE -ne 0) { throw "数据层测速失败。" }

"`n== 界面（正式版） =="
dotnet build "$root\src\Suizhai" -c Release -p:PerfBuild=true -o $out | Out-Null
if ($LASTEXITCODE -ne 0) { throw "编译失败。" }
$result = Join-Path $root "artifacts\perf\ui-result.txt"
if (Test-Path $result) { Remove-Item $result }
$p = Start-Process -FilePath (Join-Path $out "Suizhai.exe") -ArgumentList @("--data", "`"$Data`"", "--tray", "--debug-perf", "`"$result`"") -PassThru
if (-not $p.WaitForExit(180000)) { Stop-Process -Id $p.Id -Force; throw "界面测速超时。" }
Get-Content $result -Encoding utf8