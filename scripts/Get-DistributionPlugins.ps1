#requires -Version 7.4
# Read source metadata only; never build or load a plugin.
param([Parameter(Mandatory)][string]$Repository, [switch]$SelectOne)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Repository))
$pluginRoot = Join-Path $repo 'Plugins'
if (!(Test-Path -LiteralPath $pluginRoot)) {
    if ($SelectOne) { throw 'Plugins 下没有可发布的插件。' }
    return
}
foreach ($path in @($repo, $pluginRoot)) {
    if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "随包插件路径不能经过链接：$path"
    }
}
$directories = @(foreach ($directory in Get-ChildItem -LiteralPath $pluginRoot -Directory -Force | Sort-Object Name) {
    if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        if ($SelectOne) { continue }
        throw "随包插件路径不能经过链接：$($directory.FullName)"
    }
    if (Test-Path -LiteralPath (Join-Path $directory.FullName 'plugin.json')) { $directory }
})
if ($SelectOne) {
    if (!$directories.Count) { throw 'Plugins 下没有可发布的插件。' }
    # Labels are optional. Build-Plugin validates the selected manifest before publishing the SDK.
    for ($i = 0; $i -lt $directories.Count; $i++) {
        $directory = $directories[$i]
        $label = $directory.Name
        try {
            $file = Get-Item -LiteralPath (Join-Path $directory.FullName 'plugin.json') -Force
            if (!($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                $name = & (Join-Path $PSScriptRoot 'Read-PluginManifest.ps1') -Path $file.FullName -NameOnly
                if ($name -match '^\P{Cc}+\z') { $label = "$name  ($label)" }
            }
        } catch { Write-Verbose $_.Exception.Message }
        Write-Host "  $($i + 1). $label"
    }
    $choice = Read-Host '请输入插件编号，直接回车取消'
    if ([string]::IsNullOrWhiteSpace($choice)) { return }
    $index = 0
    if (![int]::TryParse($choice, [ref]$index) -or $index -lt 1 -or $index -gt $directories.Count) { throw '插件编号无效。' }
    $directories = @($directories[$index - 1])
}
$seenIds = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($directory in $directories) {
    $manifestPath = Join-Path $directory.FullName 'plugin.json'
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
    if ($SelectOne) { return $project }
    $manifest = & (Join-Path $PSScriptRoot 'Read-PluginManifest.ps1') -Path $manifestPath -TargetRuntime 'win-x64'
    if (!$seenIds.Add($manifest.id)) { throw "随包插件 ID 重复：$($manifest.id)" }
    [pscustomobject]@{ Project = $project; Id = $manifest.id; Version = $manifest.version }
}
