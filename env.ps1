# 在当前 PowerShell 会话中优先启用项目内便携 .NET SDK（若不存在则无缝沿用系统已安装的 .NET 10 SDK）。
# 用法：. .\env.ps1
$root = $PSScriptRoot
$localDotnet = Join-Path $root '.tools\dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'

if (Test-Path (Join-Path $localDotnet 'dotnet.exe')) {
    $env:DOTNET_ROOT = $localDotnet
    $env:DOTNET_CLI_HOME = Join-Path $root '.tools\cli-home'
    $env:NUGET_PACKAGES = Join-Path $root '.tools\nuget-packages'
    $env:DOTNET_MULTILEVEL_LOOKUP = '0'
    if (-not ($env:PATH -like "$localDotnet;*")) {
        $env:PATH = "$localDotnet;$env:PATH"
    }
}
