#requires -Version 7.4
[CmdletBinding(DefaultParameterSetName = 'Project')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Project')][string]$Project,
    [Parameter(Mandatory, ParameterSetName = 'Select')][switch]$SelectPlugin,
    [ValidateNotNullOrWhiteSpace()][string]$HostSdkDir,
    [ValidateNotNullOrWhiteSpace()][string]$Output
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DistributionFiles.ps1')
$repo = Split-Path $PSScriptRoot
if ($SelectPlugin) {
    $Project = & (Join-Path $PSScriptRoot 'Get-DistributionPlugins.ps1') -Repository $repo -SelectOne
    if (!$Project) { Write-Host '已取消发布。'; return }
}
$Project = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Project)
$projectRoot = Split-Path $Project
$hostFiles = $null
$runtime = 'win-x64'
if ($HostSdkDir) {
    $HostSdkDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($HostSdkDir)
    $hostDeps = Get-Content -LiteralPath (Join-Path $HostSdkDir 'TractorTool.deps.json') -Raw | ConvertFrom-Json -AsHashtable
    if ($hostDeps.runtimeTarget.name -match '/([^/]+)$') { $runtime = $Matches[1] }
}
$manifest = & (Join-Path $PSScriptRoot 'Read-PluginManifest.ps1') -Path (Join-Path $projectRoot 'plugin.json') -TargetRuntime $runtime
if (!$HostSdkDir -or !$Output) {
    $run = New-LocalPublishPath
    if (!$Output) { $Output = Join-Path $run 'plugin' }
    if (!$HostSdkDir) {
        $HostSdkDir = Join-Path $run 'host'
        & (Join-Path $PSScriptRoot 'Publish-Host.ps1') -Output $HostSdkDir
        $hostFiles = @(Get-DistributionFiles $HostSdkDir)
        $hostDeps = Get-Content -LiteralPath (Join-Path $HostSdkDir 'TractorTool.deps.json') -Raw | ConvertFrom-Json -AsHashtable
    }
}
foreach ($assembly in @('TractorTool.Contracts.dll', 'TractorTool.UI.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $HostSdkDir $assembly) -PathType Leaf)) { throw 'HostSdkDir 必须指向已经发布的宿主。' }
}
. (Join-Path $PSScriptRoot 'PluginPackagePolicy.ps1')
$hostConfig = Get-Content -LiteralPath (Join-Path $HostSdkDir 'TractorTool.runtimeconfig.json') -Raw | ConvertFrom-Json -AsHashtable
$sdkPolicy = Get-PluginSdkAssemblyPolicy $hostConfig $hostDeps
$hostAvalonia = @($hostDeps.libraries.Keys | Where-Object { $_ -like 'Avalonia/*' -and $hostDeps.libraries[$_].type -eq 'package' })
if ($hostAvalonia.Count -ne 1) { throw '已发布宿主的 TractorTool.deps.json 缺少唯一的 Avalonia 包版本。' }
$hostAvaloniaVersion = $hostAvalonia[0].Split('/')[1]
if ($manifest.AvaloniaVersion -cne $hostAvaloniaVersion) {
    throw "Avalonia 版本不兼容：插件声明 '$($manifest.AvaloniaVersion)'，目标宿主为 '$hostAvaloniaVersion'。"
}
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if ((Test-Path -LiteralPath $destination) -and (Get-ChildItem -LiteralPath $destination -Force | Select-Object -First 1)) {
    throw '插件输出目录必须为空，避免覆盖旧包。'
}
$files = Join-Path $destination 'files'
# Normal restore is required when switching between source SDK references and published DLLs.
$assetsPathFile = [IO.Path]::GetTempFileName()
Push-Location $projectRoot
try {
    dotnet build $Project -t:Rebuild -c Release -m:1 -nr:false "-p:HostSdkDir=$HostSdkDir" "-p:Version=$($manifest.version)" -o $files `
        -getProperty:ProjectAssetsFile "-getResultOutputFile:$assetsPathFile"
    if ($LASTEXITCODE -ne 0) { throw '插件构建失败。' }
    $assetsPath = (Get-Content -LiteralPath $assetsPathFile -Raw).Trim()
    $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json -AsHashtable
} finally {
    Pop-Location
    Remove-Item -LiteralPath $assetsPathFile
}
foreach ($package in $assets.libraries.Keys) {
    if ($package -like 'Avalonia/*' -and $assets.libraries[$package].type -eq 'package' -and $package.Split('/')[1] -cne $hostAvaloniaVersion) {
        throw "插件还原了 $package，目标宿主使用 $($hostAvalonia[0])。请按目标宿主基线重新编译。"
    }
}
$licenses = Join-Path $files 'Licenses'
# Only collect this known license when the package actually ships; MVVM is not an SDK requirement.
if (Test-Path -LiteralPath (Join-Path $files 'CommunityToolkit.Mvvm.dll') -PathType Leaf) {
    $toolkit = @($assets.libraries.Keys | Where-Object { $_ -like 'CommunityToolkit.Mvvm/*' })
    if ($toolkit.Count -ne 1) { throw '未找到唯一的 MVVM 还原版本。' }
    $packagePath = $assets.libraries[$toolkit[0]].path
    $packageRoot = @($assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $packagePath } |
        Where-Object { Test-Path -LiteralPath (Join-Path $_ 'License.md') }) | Select-Object -First 1
    if (!$packageRoot) { throw '未找到本次还原包的 MVVM 许可。' }
    New-Item -ItemType Directory -Path $licenses -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $packageRoot 'License.md') -Destination (Join-Path $licenses 'CommunityToolkit.Mvvm.md')
    Copy-Item -LiteralPath (Join-Path $packageRoot 'ThirdPartyNotices.txt') -Destination $licenses
}
$privateLicenses = Join-Path $projectRoot 'Licenses'
if (Test-Path -LiteralPath $privateLicenses) {
    New-Item -ItemType Directory -Path $licenses -Force | Out-Null
    Get-ChildItem -LiteralPath $privateLicenses -Force | Copy-Item -Destination $licenses -Recurse -Force
}
# Only direct projects in this repository's Plugins directory are official plugins.
# An external project may use the same SDK with its own license.
$official = (Split-Path $projectRoot) -eq (Join-Path $repo 'Plugins')
if ($official) {
    [IO.File]::Copy((Join-Path $repo 'LICENSE'), (Join-Path $files 'TractorTool-LICENSE.txt'))
    [IO.File]::Copy((Join-Path $repo 'TractorTool-SOURCE.txt'), (Join-Path $files 'TractorTool-SOURCE.txt'))
}
# CreateFromDirectory can follow links without preserving them in the ZIP.
if (Get-ChildItem -LiteralPath $files -Recurse -Force -Attributes ReparsePoint | Select-Object -First 1) {
    throw '插件构建输出不能包含链接。'
}
$archive = Join-Path $destination "$($manifest.id)-$($manifest.version).zip"
$temporary = "$archive.partial"
try {
    [IO.Compression.ZipFile]::CreateFromDirectory($files, $temporary)
    $checked = Read-PluginArchive $temporary $manifest $sdkPolicy $runtime -RequireProjectLicense:$official
    if ($checked.Manifest.AvaloniaVersion -cne $hostAvaloniaVersion) { throw '构建输出与目标宿主的 Avalonia 版本不一致。' }
    if ($null -ne $hostFiles) { Assert-HostFilesUnchanged $hostFiles @(Get-DistributionFiles $HostSdkDir) }
    [IO.File]::Move($temporary, $archive)
} finally { [IO.File]::Delete($temporary) }
(Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash | Set-Content -LiteralPath "$archive.sha256" -Encoding ascii
Write-Output "插件 ZIP：$archive"
