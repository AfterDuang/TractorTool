#requires -Version 7.4
# Static artifact checks only: never load assemblies or start the application.
param(
    [Parameter(Mandatory)][string]$AssetsDir,
    [string]$ExpectedTag,
    [string]$ExpectedCommit
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'PluginPackagePolicy.ps1')
$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($AssetsDir)
$checksums = @{}
foreach ($line in (Get-Content -LiteralPath (Join-Path $root 'SHA256SUMS'))) {
    if ($line -notmatch '^([A-Fa-f0-9]{64})  ([^/\\:]+)$' -or $Matches[2] -in @('.', '..', 'SHA256SUMS')) { throw 'SHA256SUMS 格式无效。' }
    $name = $Matches[2]
    if ($checksums.ContainsKey($name)) { throw "重复的校验文件名：$name" }
    $checksums[$name] = $Matches[1]
    if ((Get-FileHash -LiteralPath (Join-Path $root $name)).Hash -ne $checksums[$name]) { throw "产物哈希不匹配：$name" }
}
$actual = @(Get-ChildItem -LiteralPath $root -File | Where-Object Name -ne 'SHA256SUMS')
if ($actual.Count -ne $checksums.Count) { throw '产物存在未登记文件。' }
$release = Get-Content -LiteralPath (Join-Path $root 'release.json') -Raw | ConvertFrom-Json
if ($release.runtime -cne 'win-x64') { throw '分发目标必须是 win-x64。' }
if ($release.plugins -isnot [array]) { throw '发布插件记录必须是数组。' }
if ($ExpectedTag -or $ExpectedCommit) {
    if ($ExpectedTag -cnotmatch '^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-[0-9A-Za-z]+([.-][0-9A-Za-z]+)*)?$' -or
        $ExpectedTag -cne "v$($release.version)" -or $ExpectedCommit -notmatch '^[a-fA-F0-9]{40}$' -or
        $release.sourceCommit -ne $ExpectedCommit -or $release.sourceDirty -isnot [bool] -or $release.sourceDirty -or
        $release.schemaVersion -ne 1 -or $release.product -cne 'TractorTool') {
        throw 'Release 身份不匹配：标签、构建版本、源码提交必须一致，且构建工作区必须干净。'
    }
    if (!$checksums.ContainsKey('installer.json')) { throw 'Release 缺少 Windows 安装器。' }
}
if (!$checksums.ContainsKey($release.archive)) { throw '宿主 ZIP 未登记。' }
if ($checksums.ContainsKey('installer.json') -ne $checksums.ContainsKey("TractorTool-$($release.version)-win-x64-setup.exe")) { throw '安装器与来源记录必须成对提供。' }
if ($checksums.ContainsKey('installer.json')) {
    $installer = Get-Content -LiteralPath (Join-Path $root 'installer.json') -Raw | ConvertFrom-Json
    if ($installer.version -ne $release.version -or $installer.archive -ne "TractorTool-$($release.version)-win-x64-setup.exe" -or
        !$checksums.ContainsKey($installer.archive) -or $installer.sourceArchive -ne $release.archive -or
        $installer.sourceSha256 -ne $checksums[$release.archive] -or $installer.sourceCommit -ne $release.sourceCommit -or
        $installer.sourceDirty -ne $release.sourceDirty) { throw '安装器来源与 ZIP 分发不一致。' }
}
function Assert-NoExternalPackages($Inventory, $Manifests, [string]$Runtime, $HostDependencies) {
    # A plugin can reference a package whose download recipe is supplied by a different plugin.
    $requirements = @{}
    $packagesByPath = @{}
    $toolFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $hostNativeFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    # Published host dependencies establish provenance. A native DLL name alone cannot distinguish
    # the host's runtime from an independent version requested by a plugin.
    foreach ($target in $HostDependencies.targets.Values) {
        foreach ($library in $target.Values) {
            if ($library.native) {
                foreach ($path in $library.native.Keys) { $null = $hostNativeFiles.Add([IO.Path]::GetFileName($path)) }
            }
        }
    }
    $archiveHashes = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($manifest in $Manifests) {
        $required = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $requirements[$manifest.id] = $required
        foreach ($dependency in $manifest.dependencies) {
            $package = "$($dependency.id)/$($dependency.version)"
            $null = $required.Add($package)
            foreach ($download in $dependency.downloads) {
                if ($download.Archives.Count -eq 0) { $null = $archiveHashes.Add($download.sha256) }
                else { foreach ($archive in $download.Archives) { $null = $archiveHashes.Add($archive.Sha256) } }
                if ($download.rid -cne $Runtime) { continue }
                foreach ($tool in $download.Tools.GetEnumerator()) { $null = $toolFiles.Add([IO.Path]::GetFileName($tool.Value.Path.Replace('\', '/'))) }
                $paths = @($download.Tools.GetEnumerator() | ForEach-Object { $_.Value.Path }) +
                    @($download.Libraries.GetEnumerator() | ForEach-Object Value)
                $blockedPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
                foreach ($entryPath in $paths) { $null = $blockedPaths.Add('file:' + [IO.Path]::GetFileName($entryPath.Replace('\', '/'))) }
                foreach ($archive in $download.Archives) {
                    foreach ($mapping in $archive.Files.GetEnumerator()) {
                        $target = $mapping.Value
                        # Block both original and installed binary names. Resources match only their
                        # exact path within the host/plugin, so supplementary licenses remain legal.
                        if ([IO.Path]::GetExtension($mapping.Key) -in @('.dll', '.exe')) {
                            $null = $blockedPaths.Add('file:' + [IO.Path]::GetFileName($mapping.Key))
                        }
                        $blockedPath = if ([IO.Path]::GetExtension($target) -in @('.dll', '.exe')) { 'file:' + [IO.Path]::GetFileName($target) } else { 'path:' + $target }
                        $null = $blockedPaths.Add($blockedPath)
                    }
                }
                foreach ($blockedPath in $blockedPaths) {
                    if (!$packagesByPath.ContainsKey($blockedPath)) {
                        $packagesByPath[$blockedPath] = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
                    }
                    $null = $packagesByPath[$blockedPath].Add($package)
                }
            }
        }
    }
    foreach ($file in $Inventory.GetEnumerator()) {
        $path = $file.Key
        if ($archiveHashes.Contains($file.Value)) { throw "分发包混入已声明的外部下载归档：$path" }
        if (!$path.Contains('/') -and $hostNativeFiles.Contains($path) -and !$toolFiles.Contains($path)) { continue }
        $parts = $path.Split('/')
        $isPlugin = $path.StartsWith('Plugins/', [StringComparison]::OrdinalIgnoreCase)
        $relative = if ($isPlugin) { $parts[3..($parts.Length - 1)] -join '/' } else { $path }
        foreach ($key in @(('file:' + $parts[-1]), ('path:' + $relative))) {
            $packages = $packagesByPath[$key]
            if ($null -eq $packages) { continue }
            # A private file in an unrelated plugin may legitimately have the same name.
            if (!$isPlugin -or $requirements[$parts[1]].Overlaps($packages)) {
                throw "分发包混入已声明的外部依赖文件：$path"
            }
        }
    }
}
$zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $root $release.archive))
try {
    $entries = Get-ZipFiles $zip "$($release.bundleDirectory)/"
    # Older distributions predate the project's license declaration.
    $licensed = $null -ne $release.projectLicense
    if ($licensed) {
        if ($release.projectLicense -cne 'MPL-2.0') { throw '不支持的项目许可声明。' }
        Assert-ProjectLicense $entries
    }
    $hostConfig = Read-ZipText $entries['TractorTool.runtimeconfig.json'] | ConvertFrom-Json -AsHashtable
    $hostDeps = Read-ZipText $entries['TractorTool.deps.json'] | ConvertFrom-Json -AsHashtable
    $sdkPolicy = Get-PluginSdkAssemblyPolicy $hostConfig $hostDeps
    foreach ($name in $sdkPolicy) {
        if (!$entries.ContainsKey("$name.dll")) { throw "缺少宿主 SDK 文件：$name.dll" }
    }
    $inventory = @(Read-ZipText $entries['files.json'] | ConvertFrom-Json)
    $listed = @{}
    foreach ($item in $inventory) {
        if ($listed.ContainsKey($item.path) -or !$entries.ContainsKey($item.path)) { throw "文件清单无效：$($item.path)" }
        $entry = $entries[$item.path]
        if ($entry.Length -ne $item.size -or (Get-ZipHash $entry) -ne $item.sha256) { throw "ZIP 内容校验失败：$($item.path)" }
        $listed[$item.path] = $item.sha256
    }
    if ($entries.Count -ne $listed.Count + 1 -or $listed.ContainsKey('files.json')) { throw 'ZIP 存在清单外文件。' }
    foreach ($required in @('TractorTool.exe', 'TractorTool.dll', 'TractorTool.Contracts.dll', 'TractorTool.UI.dll', 'THIRD-PARTY-NOTICES.md', 'Licenses/dependencies.json')) {
        if (!$listed.ContainsKey($required)) { throw "缺少分发文件：$required" }
    }
    if ((Get-ZipHash $entries['release.json']) -ne $checksums['release.json']) { throw '内外发布元数据不一致。' }
    if (@($entries.Keys | Where-Object { $_ -match '^Packages/|(^|/)bootstrap\.json$|(^|/)(Config|Data|Logs|Cache|\.management)/|(^|/)(Test\.Independent|IndependentPlugin)(/|\.)' }).Count) { throw '分发包混入用户数据或测试插件。' }
    $pluginIds = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $manifests = [Collections.Generic.List[object]]::new()
    $pluginFileCount = 0
    foreach ($plugin in $release.plugins) {
        if ($plugin.id -isnot [string] -or $plugin.version -isnot [string] -or !$pluginIds.Add($plugin.id) -or
            $plugin.path -cne "Plugins/$($plugin.id)/$($plugin.version)" -or
            $plugin.archive -cne "$($plugin.id)-$($plugin.version).zip") { throw '发布插件记录重复或路径不一致。' }
        if (!$checksums.ContainsKey($plugin.archive)) { throw '插件 ZIP 未登记。' }
        $checked = Read-PluginArchive (Join-Path $root $plugin.archive) $plugin $sdkPolicy $release.runtime $listed
        $prefix = "$($plugin.path)/"
        if ($licensed) {
            foreach ($notice in 'TractorTool-LICENSE.txt', 'TractorTool-SOURCE.txt') {
                if ($listed["$prefix$notice"] -ne $listed[$notice]) { throw "插件许可材料与宿主不一致：$prefix$notice" }
            }
        }
        if (@($listed.Keys | Where-Object { $_.StartsWith($prefix, [StringComparison]::Ordinal) }).Count -ne $checked.FileCount) {
            throw '整包与独立插件文件数量不一致。'
        }
        $manifests.Add($checked.Manifest)
        $pluginFileCount += $checked.FileCount
    }
    if (@($listed.Keys | Where-Object { $_.StartsWith('Plugins/', [StringComparison]::OrdinalIgnoreCase) }).Count -ne $pluginFileCount) {
        throw '整包含有未登记的插件文件。'
    }
    Assert-NoExternalPackages $listed $manifests $release.runtime $hostDeps
    Write-Output "静态分发校验通过：$($listed.Count) 个文件，$($release.plugins.Count) 个插件；未运行应用。"
} finally { $zip.Dispose() }
