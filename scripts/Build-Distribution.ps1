#requires -Version 7.4
param(
    [ValidateNotNullOrWhiteSpace()][string]$Output,
    [string]$Version,
    [ValidateNotNullOrWhiteSpace()][string]$CompilerPath,
    [ValidateSet('zip', 'installer')][string]$Kind
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DistributionFiles.ps1')
$repo = Split-Path $PSScriptRoot
if ($Kind -eq 'zip' -and $CompilerPath) { throw 'ZIP 模式不使用 CompilerPath，请移除编译器路径或选择 installer。' }
if (!$Output) { $Output = Join-Path (New-LocalPublishPath) 'distribution' }
if (!$Version) {
    [xml]$props = Get-Content -LiteralPath (Join-Path $repo 'Directory.Build.props') -Raw
    $Version = [string]$props.Project.PropertyGroup.Version.'#text'
}
if ($Version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-[0-9A-Za-z]+([.-][0-9A-Za-z]+)*)?$') {
    throw '版本必须为三段数字，可附加预发布后缀。'
}
$selectedPlugins = @(& (Join-Path $PSScriptRoot 'Get-DistributionPlugins.ps1') -Repository $repo)
$destination = Get-NewDistributionPath $Output
$sourceCommit = git -C $repo rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw '无法读取源码提交。' }
$sourceChanges = @(git -C $repo status --porcelain)
if ($LASTEXITCODE -ne 0) { throw '无法读取源码工作区状态。' }
Push-Location $repo
try {
    $sdk = dotnet --version
    if ($LASTEXITCODE -ne 0) { throw '无法读取 .NET SDK 版本。' }
} finally { Pop-Location }
$bundleName = "TractorTool-$Version-win-x64"
$bundle = Join-Path $destination "layout/$bundleName"
$assetsDir = Join-Path $destination 'assets'
New-Item -ItemType Directory -Path $assetsDir | Out-Null
if ($Kind -eq 'installer' -and !$CompilerPath) {
    $CompilerPath = & (Join-Path $PSScriptRoot 'Get-InnoCompiler.ps1') -Output (Join-Path $destination 'work/inno')
}
& (Join-Path $PSScriptRoot 'Publish-Host.ps1') -Output $bundle -Version $Version
& (Join-Path $PSScriptRoot 'Export-DependencyNotices.ps1') `
    -AssetsFile (Join-Path $repo 'TractorTool/obj/project.assets.json') `
    -DepsFile (Join-Path $bundle 'TractorTool.deps.json') -Output (Join-Path $bundle 'Licenses')
Copy-Item -LiteralPath (Join-Path $repo 'packaging/README.txt') -Destination $bundle

# Plugins reference this published SDK. Building them must not alter the host.
$hostFiles = @(Get-DistributionFiles $bundle)
$plugins = @()
Write-Host "随包插件：$($selectedPlugins.Count) 个"
foreach ($plugin in $selectedPlugins) {
    Write-Host "构建插件：$($plugin.Id) $($plugin.Version)"
    $pluginOutput = Join-Path $destination "work/plugins/$($plugin.Id)"
    & (Join-Path $PSScriptRoot 'Build-Plugin.ps1') -Project $plugin.Project -HostSdkDir $bundle -Output $pluginOutput
    $files = Join-Path $pluginOutput 'files'
    $manifest = & (Join-Path $PSScriptRoot 'Read-PluginManifest.ps1') -Path (Join-Path $files 'plugin.json')
    if ($manifest.id -cne $plugin.Id -or $manifest.version -cne $plugin.Version) { throw '插件构建前后身份不一致，请重新发布。' }
    $installPath = "Plugins/$($manifest.id)/$($manifest.version)"
    $install = Join-Path $bundle $installPath
    New-Item -ItemType Directory -Path $install | Out-Null
    Get-ChildItem -LiteralPath $files -Force | Copy-Item -Destination $install -Recurse -Force
    $archive = "$($manifest.id)-$($manifest.version).zip"
    Copy-Item -LiteralPath (Join-Path $pluginOutput $archive) -Destination $assetsDir
    $plugins += [ordered]@{ id = $manifest.id; version = $manifest.version; path = $installPath; archive = $archive }
}
$release = [ordered]@{
    schemaVersion = 1; product = 'TractorTool'; version = $Version; runtime = 'win-x64'; installationProtocol = 1
    projectLicense = 'MPL-2.0'
    informationalVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $bundle 'TractorTool.dll')).ProductVersion
    sourceCommit = $sourceCommit; sourceDirty = ($sourceChanges.Count -gt 0); sdkVersion = $sdk
    createdUtc = [DateTimeOffset]::UtcNow.ToString('O'); archive = "$bundleName.zip"; bundleDirectory = $bundleName
    plugins = $plugins
}
$release | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $bundle 'release.json') -Encoding utf8
Copy-Item -LiteralPath (Join-Path $bundle 'release.json') -Destination $assetsDir
$files = @(Get-DistributionFiles $bundle)
# Verify-Distribution checks every Plugins/ file against the independent ZIPs.
Assert-HostFilesUnchanged $hostFiles @($files | Where-Object { $_.path -cne 'release.json' -and $_.path -cnotlike 'Plugins/*' })
ConvertTo-Json -InputObject $files -Depth 4 | Set-Content -LiteralPath (Join-Path $bundle 'files.json') -Encoding utf8
[IO.Compression.ZipFile]::CreateFromDirectory($bundle, (Join-Path $assetsDir "$bundleName.zip"), [IO.Compression.CompressionLevel]::Optimal, $true)
Write-DistributionChecksums $assetsDir
if ($CompilerPath) {
    $installerOutput = Join-Path $destination 'work/installer'
    & (Join-Path $PSScriptRoot 'Build-Installer.ps1') -AssetsDir $assetsDir -Output $installerOutput -CompilerPath $CompilerPath
    Copy-Item -LiteralPath (Join-Path $installerOutput "assets/$bundleName-setup.exe"), (Join-Path $installerOutput 'assets/installer.json') -Destination $assetsDir
    Write-DistributionChecksums $assetsDir
}
& (Join-Path $PSScriptRoot 'Verify-Distribution.ps1') -AssetsDir $assetsDir
Write-Output "分发产物：$assetsDir"
