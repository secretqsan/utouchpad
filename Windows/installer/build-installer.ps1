#requires -Version 5.1
<#
.SYNOPSIS
    Builds the Utochpad Windows installer (Utochpad-Setup-<version>.exe).

.DESCRIPTION
    Publishes the service, credential provider, and framework-dependent WinUI
    control panel, builds viiper.exe when needed, stages everything, and
    compiles the Inno Setup script. The installer only detects the USBip
    driver; all other runtimes are neither checked nor installed.

    Inno Setup itself is a build-machine prerequisite that must be installed
    by the user and available as `iscc` on PATH (or passed via -Iscc). The
    script never downloads, extracts or otherwise ships Inno Setup.

.PARAMETER Version
    Installer version. Defaults to VERSION in the repository root .env file.

.PARAMETER PanelPublishDir
    Use a previously published framework-dependent WinUI panel directory.

.PARAMETER SkipPanel
    Reuse the framework-dependent WinUI publish output in .build\panel-publish.

.PARAMETER SkipViiper
    Reuse .build\viiper\viiper.exe instead of rebuilding it.

.PARAMETER ForceViiper
    Rebuild viiper.exe even when .build\viiper\viiper.exe exists.

.PARAMETER Iscc
    Path to ISCC.exe. Defaults to iscc on PATH.

.EXAMPLE
    .\Windows\installer\build-installer.ps1

.EXAMPLE
    .\Windows\installer\build-installer.ps1 -ForceViiper
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$PanelPublishDir,
    [switch]$SkipPanel,
    [switch]$SkipViiper,
    [switch]$ForceViiper,
    [string]$Iscc
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$scriptRoot = $PSScriptRoot
$windowsRoot = Split-Path -Parent $scriptRoot
$repoRoot = Split-Path -Parent $windowsRoot
$serviceProject = Join-Path $windowsRoot 'Service\Utochpad.Service\Utochpad.Service.csproj'
$cpProject = Join-Path $windowsRoot 'Service\Utochpad.CredentialProvider\Utochpad.CredentialProvider.csproj'
$panelProject = Join-Path $windowsRoot 'panel\Utochpad.Panel.csproj'
$artifactsDir = Join-Path $repoRoot '.build\installer'
$stagingDir = Join-Path $artifactsDir 'staging'

function Write-Step([string]$Text) {
    Write-Host "==> $Text" -ForegroundColor Cyan
}

function Assert-ExitCode([string]$What) {
    if ($LASTEXITCODE -ne 0) {
        throw "$What 失败（退出码 $LASTEXITCODE）。"
    }
}

function Assert-PanelPublish([string]$PublishDir) {
    foreach ($file in @('Utochpad.exe', 'Utochpad.dll', 'Utochpad.deps.json', 'Utochpad.runtimeconfig.json', 'Utochpad.pri')) {
        if (-not (Test-Path -LiteralPath (Join-Path $PublishDir $file))) {
            throw "WinUI 面板发布目录不完整，缺少 $file：$PublishDir"
        }
    }
}

if (-not $Version) {
    $Version = ((Get-Content -LiteralPath (Join-Path $repoRoot '.env') -Encoding UTF8) -match '^VERSION=') -replace '^VERSION=', ''
    $Version = "$Version".Trim()
}
if ($Version -notmatch '^\d+(\.\d+){1,3}$') {
    throw "版本号必须是 1.2.3 或 1.2.3.4 格式，实际为：$Version"
}
$versionParts = @($Version.Split('.'))
while ($versionParts.Count -lt 4) { $versionParts += '0' }
$versionQuad = ($versionParts[0..3] -join '.')

Write-Host "Utochpad 安装包构建" -ForegroundColor Green
Write-Host "版本：$Version"
Write-Host "输出：$artifactsDir"

Write-Step '准备暂存目录'

if (Test-Path -LiteralPath $stagingDir) {
    Remove-Item -LiteralPath $stagingDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path `
    (Join-Path $stagingDir 'Service'), `
    (Join-Path $stagingDir 'CP'), `
    (Join-Path $stagingDir 'Panel'), `
    (Join-Path $stagingDir 'Viiper') | Out-Null

Write-Step '发布 Windows 服务（自包含）'

$serviceOut = Join-Path $stagingDir 'Service'
& dotnet publish $serviceProject -c Release -r win-x64 --self-contained true "-p:Version=$Version" -o $serviceOut --nologo
Assert-ExitCode '发布 Windows 服务'

Write-Step '发布凭据提供程序（框架依赖）'

$cpOut = Join-Path $stagingDir 'CP'
& dotnet publish $cpProject -c Release -r win-x64 --self-contained false "-p:Version=$Version" -o $cpOut --nologo
Assert-ExitCode '发布凭据提供程序'

Write-Step '发布 WinUI 控制面板'

$panelOut = Join-Path $stagingDir 'Panel'
$publishDir = Join-Path $repoRoot '.build\panel-publish'

if ($PanelPublishDir) {
    $publishDir = (Resolve-Path -LiteralPath $PanelPublishDir).Path
}
elseif (-not $SkipPanel) {
    if (Test-Path -LiteralPath $publishDir) {
        Remove-Item -LiteralPath $publishDir -Recurse -Force
    }
    & dotnet publish $panelProject -c Release -r win-x64 --self-contained false `
        -p:WindowsAppSDKSelfContained=false -p:PublishTrimmed=false -p:PublishSingleFile=false `
        "-p:Version=$Version" -o $publishDir --nologo
    Assert-ExitCode '发布 WinUI 控制面板'
}

Assert-PanelPublish $publishDir
Copy-Item -Path (Join-Path $publishDir '*') -Destination $panelOut -Recurse -Force
$panelSize = (Get-ChildItem -LiteralPath $panelOut -File -Recurse | Measure-Object Length -Sum).Sum
Write-Host ("  {0} ({1:N1} MB)" -f $publishDir, ($panelSize / 1MB))

Write-Step '准备 VIIPER'

$viiperExe = Join-Path $repoRoot '.build\viiper\viiper.exe'
if ($ForceViiper -or (-not $SkipViiper -and -not (Test-Path -LiteralPath $viiperExe))) {
    & (Join-Path $scriptRoot 'build-viiper.ps1')
    Assert-ExitCode '构建 VIIPER'
}
Copy-Item -LiteralPath $viiperExe -Destination (Join-Path $stagingDir 'Viiper\viiper.exe') -Force
Write-Host "  $viiperExe"

Copy-Item -LiteralPath (Join-Path $scriptRoot 'THIRD-PARTY-NOTICES.txt') `
    -Destination (Join-Path $stagingDir 'THIRD-PARTY-NOTICES.txt') -Force
Copy-Item -LiteralPath (Join-Path $scriptRoot 'GPL-3.0.txt') `
    -Destination (Join-Path $stagingDir 'GPL-3.0.txt') -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') `
    -Destination (Join-Path $stagingDir 'LICENSE-APACHE-2.0.txt') -Force

Write-Step '编译安装包'

$isccPath = if ($Iscc) { $Iscc } else { 'iscc' }
New-Item -ItemType Directory -Force -Path $artifactsDir | Out-Null

$isccArgs = @(
    "-DAppVersion=$Version",
    "-DAppVersionQuad=$versionQuad",
    "-DStagingDir=$stagingDir",
    "-DOutputDir=$artifactsDir",
    (Join-Path $scriptRoot 'Utochpad.iss')
)

& $isccPath @isccArgs
Assert-ExitCode '编译安装包'

$setupPath = Join-Path $artifactsDir "Utochpad-Setup-$Version.exe"
$item = Get-Item -LiteralPath $setupPath
Write-Step '完成'
Write-Host ("{0}  ({1:N1} MB)" -f $item.FullName, ($item.Length / 1MB)) -ForegroundColor Green
Write-Host '安装包会：'
Write-Host '  - 停止并替换旧服务与凭据提供程序；'
Write-Host '  - 检测 USBip 驱动，缺失时提示用户自行安装；'
Write-Host '  - 注册凭据提供程序、防火墙规则与开始菜单快捷方式；'
Write-Host '  - 在“应用和功能”中提供卸载入口，并可选择保留配对数据。'
