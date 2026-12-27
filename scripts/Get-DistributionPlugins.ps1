#requires -Version 7.4
# Read source metadata only; never build or load a plugin.
param([Parameter(Mandatory)][string]$Repository)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Repository))
$pluginRoot = Join-Path $repo 'Plugins'
if (!(Test-Path -LiteralPath $pluginRoot)) { return }
foreach ($path in @($repo, $pluginRoot)) {
    if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "随包插件路径不能经过链接：$path"
    }
}
$seenIds = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($directory in (Get-ChildItem -LiteralPath $pluginRoot -Directory -Force | Sort-Object Name)) {
    if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "随包插件路径不能经过链接：$($directory.FullName)" }
    $manifestPath = Join-Path $directory.FullName 'plugin.json'
    if (!(Test-Path -LiteralPath $manifestPath)) { continue }
    # Only direct plugin projects; never discover build outputs or nested helper projects.
    $projects = @(Get-ChildItem -LiteralPath $directory.FullName -Filter '*.csproj' -File -Force)
    if ($projects.Count -ne 1) { throw "插件清单同目录必须有且仅有一个 csproj：$manifestPath" }
    $project = $projects[0].FullName
    foreach ($path in @($project, $manifestPath)) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "随包插件缺少文件：$path" }
        if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "随包插件路径不能经过链接：$path"
        }
    }
    $manifest = & (Join-Path $PSScriptRoot 'Read-PluginManifest.ps1') -Path $manifestPath
    if (!$seenIds.Add($manifest.id)) { throw "随包插件 ID 重复：$($manifest.id)" }
    [pscustomobject]@{ Project = $project; Id = $manifest.id; Version = $manifest.version }
}
