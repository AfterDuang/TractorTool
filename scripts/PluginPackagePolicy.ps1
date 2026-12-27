# The host emits its SDK inventory into runtimeconfig. Verify it against the target's managed assets
# before using it to classify DLLs. Older hosts reserved the whole Avalonia.* family.
function Get-PluginSdkAssemblyPolicy($RuntimeConfig, $HostDeps) {
    $inventory = $RuntimeConfig.runtimeOptions.configProperties.'TractorTool.PluginSdk.ReservedAssemblies'
    if ($null -eq $inventory) {
        $product = @($HostDeps.libraries.Keys | Where-Object { $_ -like 'TractorTool/*' })
        if ($product.Count -eq 1 -and [semver]($product[0].Split('/')[1]) -lt [semver]'1.1.0') { return $null }
        throw '目标宿主缺少共享程序集清单。'
    }
    $expected = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($name in 'TractorTool', 'TractorTool.Core', 'TractorTool.Contracts', 'TractorTool.UI') { [void]$expected.Add($name) }
    $target = $HostDeps.targets[$HostDeps.runtimeTarget.name]
    if (!$target) { throw '目标宿主缺少托管运行时资产。' }
    foreach ($library in $target.Values) {
        foreach ($asset in $library.runtime.Keys) {
            $file = [IO.Path]::GetFileName($asset)
            if ($file -match '^(Avalonia(\..+)?|MicroCom\.Runtime|FluentAvalonia)\.dll$' -and $file -notlike '*.resources.dll') {
                [void]$expected.Add([IO.Path]::GetFileNameWithoutExtension($file))
            }
        }
    }
    $names = $inventory -split '\|'
    if ($expected.Count -ne $names.Count -or !$expected.SetEquals([string[]]$names)) { throw '目标宿主共享程序集清单与托管运行时资产不一致。' }
    return ,$expected
}

function Assert-PluginSdkFile($Policy, [string]$Path, [string]$UiApiVersion) {
    if (!$Path.EndsWith('.dll', [StringComparison]::OrdinalIgnoreCase)) { return }
    $name = [IO.Path]::GetFileNameWithoutExtension($Path)
    if ($null -eq $Policy) {
        if ($name -match '^(TractorTool(\.Core|\.Contracts|\.UI)?|Avalonia(\..*)?|FluentAvalonia|MicroCom\.Runtime)$') {
            throw "旧版宿主禁止插件携带程序集：$Path"
        }
        return
    }
    if ($Policy.Contains($name)) { throw "插件夹带共享程序集：$Path" }
    if ($name.StartsWith('Avalonia.', [StringComparison]::OrdinalIgnoreCase) -and ($UiApiVersion -as [version]) -lt [version]'1.6') {
        throw "私有 Avalonia 扩展 $Path 需要在清单声明 UI API 1.6 或更高。"
    }
}

# A declared Python environment is prepared in DataRoot; its interpreter and venv are not plugin payload.
function Assert-PluginPythonFile($Manifest, [string]$Path) {
    if ($Manifest.PythonEnvironments.Count -eq 0) { return }
    if ([IO.Path]::GetFileName($Path.Replace('\', '/')) -in @('pyvenv.cfg', 'python.exe', 'pythonw.exe', 'uv.exe', 'uvw.exe', 'uvx.exe')) {
        throw "Python 插件不能携带受管理解释器、uv 或已安装环境：$Path"
    }
}

function Assert-PluginNodeFile($Manifest, [string]$Path) {
    if ($Manifest.NodeEnvironments.Count -eq 0) { return }
    $normalized = $Path.Replace('\', '/')
    if ([IO.Path]::GetFileName($normalized) -in @('node.exe', 'pnpm.exe', 'pnpm.cjs', 'pnpm.cmd') -or
        $normalized -match '(^|/)node_modules(/|$)') {
        throw "Node 插件不能携带受管理 Node、pnpm 或已安装环境：$Path"
    }
}

function Get-ZipHash($Entry) {
    $stream = $Entry.Open()
    try { [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) } finally { $stream.Dispose() }
}

function Read-ZipText($Entry) {
    if (!$Entry) { throw 'ZIP 缺少必要文件。' }
    $reader = [IO.StreamReader]::new($Entry.Open())
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

function Assert-ProjectLicense($Files) {
    $license = $Files['TractorTool-LICENSE.txt']
    $source = $Files['TractorTool-SOURCE.txt']
    # SHA256 of the unmodified https://www.mozilla.org/media/MPL/2.0/index.txt (LF).
    if (!$license -or (Get-ZipHash $license) -cne '3F3D9E0024B1921B067D6F7F88DEB4A60CBE7A78E76C64E3F1D7FC3B779B9D04') {
        throw '缺少或无效的 TractorTool-LICENSE.txt。'
    }
    if (!$source -or !(Read-ZipText $source).Contains('https://github.com/AfterDuang/TractorTool/releases')) {
        throw '缺少或无效的 TractorTool-SOURCE.txt。'
    }
}

# The host bundle and plugin ZIPs share path rules. Only plugin ZIPs go through PluginFiles.Extract.
function Get-ZipFiles($Archive, [string]$Prefix, [switch]$Plugin) {
    $result = @{}
    $pathKinds = @{}
    if ($Plugin) {
        if ($Archive.Entries.Count -gt 5000) { throw '插件 ZIP 文件数量超过限制。' }
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $remaining = 256MB
    }
    foreach ($entry in $Archive.Entries) {
        $name = $entry.FullName
        if (!$name.StartsWith($Prefix, [StringComparison]::Ordinal) -or $name.Contains('\') -or $name.StartsWith('/')) { throw "无效 ZIP 路径：$name" }
        $relative = $name.TrimEnd('/')
        $parts = $relative.Split('/')
        if ($Plugin) {
            if ($relative.Length -gt 240 -or $parts.Length -gt 32 -or !$names.Add($relative)) { throw "插件 ZIP 路径超限或重复：$name" }
            $type = ($entry.ExternalAttributes -shr 16) -band 0xF000
            if ($type -notin 0, 0x8000, 0x4000 -or ($entry.ExternalAttributes -band 0x400)) { throw "插件 ZIP 不接受链接或特殊文件：$name" }
            if ($entry.Length -gt $remaining) { throw '插件 ZIP 解压大小超过 256 MiB。' }
            $remaining -= $entry.Length
        }
        $path = ''
        for ($i = 0; $i -lt $parts.Length; $i++) {
            $part = $parts[$i]
            if (!$part -or $part -match '[. ]$|[<>:"|?*\x00-\x1F]|^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\.|$)') { throw "无效 ZIP 路径：$name" }
            $path = if ($path) { "$path/$part" } else { $part }
            $kind = if ($i -lt $parts.Length - 1 -or $name.EndsWith('/')) { 'directory' } else { 'file' }
            if ($pathKinds.ContainsKey($path) -and ($pathKinds[$path] -ne $kind -or $kind -eq 'file')) { throw "ZIP 路径冲突：$name" }
            $pathKinds[$path] = $kind
        }
        if (!$name.EndsWith('/')) { $result[$name.Substring($Prefix.Length)] = $entry }
    }
    return $result
}

function Read-PluginArchive([string]$Path, $Expected, $SdkPolicy, [string]$Runtime, [hashtable]$Inventory, [switch]$RequireProjectLicense) {
    if ([IO.FileInfo]::new($Path).Length -gt 256MB) { throw '插件 ZIP 不能超过 256 MiB。' }
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $files = Get-ZipFiles $zip '' -Plugin
        if ($RequireProjectLicense) { Assert-ProjectLicense $files }
        if ($files['plugin.json'].FullName -cne 'plugin.json') { throw '插件 ZIP 根目录必须包含 plugin.json。' }
        $manifest = & (Join-Path $PSScriptRoot 'Read-PluginManifest.ps1') -Entry $files['plugin.json'] -TargetRuntime $Runtime
        if ($manifest.Id -cne $Expected.Id -or $manifest.Version -cne $Expected.Version) { throw '插件清单与预期的 ID 或版本不一致。' }
        if (!$files.ContainsKey($manifest.EntryAssembly.Replace('\', '/'))) { throw "插件 ZIP 缺少入口程序集：$($manifest.EntryAssembly)" }
        foreach ($environment in @($manifest.PythonEnvironments) + @($manifest.NodeEnvironments)) {
            foreach ($descriptor in @(@($environment.Project, $environment.ProjectSha256), @($environment.Lock, $environment.LockSha256))) {
                $inputPath = $descriptor[0].Replace('\', '/')
                $inputEntry = $files[$inputPath]
                if (!$inputEntry -or $inputEntry.Length -le 0 -or $inputEntry.Length -gt 2MB -or (Get-ZipHash $inputEntry) -ne $descriptor[1]) {
                    throw "环境项目或锁文件缺失、过大或摘要不符：$inputPath"
                }
            }
        }
        foreach ($name in $files.get_Keys()) {
            Assert-PluginSdkFile $SdkPolicy $name $manifest.UiApiVersion
            Assert-PluginPythonFile $manifest $name
            Assert-PluginNodeFile $manifest $name
            if ($null -ne $Inventory -and (Get-ZipHash $files[$name]) -ne $Inventory["$($Expected.path)/$name"]) {
                throw "整包与独立插件不一致：$name"
            }
        }
        [pscustomobject]@{ Manifest = $manifest; FileCount = $files.get_Count() }
    } finally { $zip.Dispose() }
}
