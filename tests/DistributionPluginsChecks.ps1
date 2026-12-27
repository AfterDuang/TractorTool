#requires -Version 7.4
# Temporary source/ZIP fixtures only; no compilation, assembly loading, network or application execution.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$readPlugins = Join-Path $repo 'scripts/Get-DistributionPlugins.ps1'
$verify = Join-Path $repo 'scripts/Verify-Distribution.ps1'
$readManifest = Join-Path $repo 'scripts/Read-PluginManifest.ps1'
. (Join-Path $repo 'scripts/DistributionFiles.ps1')
. (Join-Path $repo 'scripts/PluginPackagePolicy.ps1')
$sample = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'IndependentPlugin/plugin.json'))
$template = $sample | ConvertFrom-Json -AsHashtable
$tempParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
$scratch = Join-Path $tempParent ('TractorTool-distribution-checks-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
function Write-Json([string]$Path, $Value) {
    ConvertTo-Json -InputObject $Value -Depth 10 | Set-Content -LiteralPath $Path -Encoding utf8
}
function New-TestManifest([string]$Id = 'Example.Plugin0', [string]$ApiVersion = '1.8') {
    $manifest = @{} + $template
    $manifest.id = $Id
    $manifest.version = '1.2.3'
    $manifest.entryAssembly = "$Id.dll"
    $manifest.apiVersion = $ApiVersion
    $manifest
}
function Expect-Rejection([scriptblock]$Action, [string]$Message) {
    try { & $Action | Out-Null }
    catch {
        if (!$_.Exception.Message.Contains($Message)) { throw }
        return
    }
    throw "应拒绝但未拒绝：$Message"
}
function Test-ManifestReaders([byte[]]$Bytes, [string]$Rejection) {
    $file = Join-Path $scratch 'plugin.json'
    [IO.File]::WriteAllBytes($file, $Bytes)
    $buffer = [IO.MemoryStream]::new()
    $writer = [IO.Compression.ZipArchive]::new($buffer, [IO.Compression.ZipArchiveMode]::Create, $true)
    try { $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($writer, $file, 'plugin.json') }
    finally { $writer.Dispose() }
    $zip = [IO.Compression.ZipArchive]::new($buffer, [IO.Compression.ZipArchiveMode]::Read)
    try {
        $entry = $zip.GetEntry('plugin.json')
        foreach ($inputArgs in @(@{ Path = $file }, @{ Entry = $entry })) {
            if ($Rejection) { Expect-Rejection { & $readManifest @inputArgs } $Rejection }
            elseif ((& $readManifest @inputArgs).Name -cne $template.name) { throw '插件清单名称解码错误。' }
        }
    } finally { $zip.Dispose() }
}
function New-DistributionFixture([string]$Name, [int]$Count, [switch]$Duplicate, [switch]$Unlisted, [switch]$MisCasedId,
    [string]$ManifestName = 'plugin.json', [switch]$MissingEntry, [hashtable]$ProjectFiles = @{},
    [hashtable]$Dependencies = @{}, [string[]]$ExtraPaths = @(), [string[]]$HostNativeFiles = @(), [string]$ApiVersion = '1.8',
    [hashtable]$PythonEnvironments = @{}, [hashtable]$PythonInputs = @{},
    [hashtable]$NodeEnvironments = @{}, [hashtable]$NodeInputs = @{}) {
    $fixture = Join-Path $scratch $Name
    $layout = Join-Path $fixture 'Bundle'
    $assets = Join-Path $fixture 'assets'
    New-Item -ItemType Directory -Path $assets, (Join-Path $layout 'Licenses') | Out-Null
    $sdkNames = @('TractorTool', 'TractorTool.Core', 'TractorTool.Contracts', 'TractorTool.UI', 'Avalonia.Controls')
    Write-Json (Join-Path $layout 'TractorTool.runtimeconfig.json') @{ runtimeOptions = @{ configProperties = @{
        'TractorTool.PluginSdk.ReservedAssemblies' = $sdkNames -join '|'
    } } }
    $hostTarget = @{
        'Avalonia/12.1.6' = @{ runtime = @{ 'lib/net10.0/Avalonia.Controls.dll' = @{} } }
    }
    if ($HostNativeFiles.Count -gt 0) {
        $native = @{}
        foreach ($path in $HostNativeFiles) { $native[$path] = @{} }
        $hostTarget['Host.Native/1.0.0'] = @{ native = $native }
    }
    Write-Json (Join-Path $layout 'TractorTool.deps.json') @{ runtimeTarget = @{ name = 'test' }; targets = @{ test = $hostTarget } }
    foreach ($file in @(($sdkNames | ForEach-Object { "$_.dll" })) + @('TractorTool.exe', 'THIRD-PARTY-NOTICES.md', 'Licenses/dependencies.json')) {
        Set-Content -LiteralPath (Join-Path $layout $file) -Value 'Static fixture, not executable.'
    }
    foreach ($relative in $ExtraPaths + @($ProjectFiles.Keys)) {
        $file = Join-Path $layout $relative
        New-Item -ItemType Directory -Path (Split-Path $file) -Force | Out-Null
        if ($ProjectFiles.ContainsKey($relative)) {
            Copy-Item -LiteralPath (Join-Path $repo $ProjectFiles[$relative]) -Destination $file
        } else { [IO.File]::WriteAllText($file, 'Fixture payload') }
    }
    $records = @()
    for ($i = 0; $i -lt $Count; $i++) {
        $id = "Example.Plugin$i"
        $path = "Plugins/$id/1.2.3"
        $directory = Join-Path $layout $path
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
        $manifest = New-TestManifest $id $ApiVersion
        if ($MisCasedId) { $manifest.id = $id.ToLowerInvariant() }
        if ($Dependencies.ContainsKey($i)) { $manifest['DePeNdEnCiEs'] = $Dependencies[$i] }
        if ($PythonEnvironments.ContainsKey($i)) { $manifest['PythonEnvironments'] = $PythonEnvironments[$i] }
        if ($NodeEnvironments.ContainsKey($i)) { $manifest['NodeEnvironments'] = $NodeEnvironments[$i] }
        if ($MissingEntry) { $manifest.entryAssembly = 'Missing.dll' }
        Write-Json (Join-Path $directory $ManifestName) $manifest
        foreach ($inputs in @($PythonInputs, $NodeInputs)) {
            foreach ($inputPath in $inputs.Keys) {
                $outputPath = Join-Path $directory $inputPath
                New-Item -ItemType Directory -Path (Split-Path $outputPath) -Force | Out-Null
                [IO.File]::WriteAllText($outputPath, $inputs[$inputPath], [Text.UTF8Encoding]::new($false))
            }
        }
        Set-Content -LiteralPath (Join-Path $directory "$id.dll") -Value 'Static fixture, not an assembly.'
        $archive = "$id-1.2.3.zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($directory, (Join-Path $assets $archive))
        $records += @{ id = $id; version = '1.2.3'; path = $path; archive = $archive }
    }
    if ($Duplicate) { $records += $records[0] }
    if ($Unlisted) {
        New-Item -ItemType Directory -Path (Join-Path $layout 'Plugins/Extra/1.0.0') | Out-Null
        Set-Content -LiteralPath (Join-Path $layout 'Plugins/Extra/1.0.0/extra.txt') -Value 'Not declared.'
    }
    $release = @{ version = '0.1.0'; runtime = 'win-x64'; archive = 'Bundle.zip'; bundleDirectory = 'Bundle'; plugins = $records }
    if ($ProjectFiles.Count) { $release.projectLicense = 'MPL-2.0' }
    Write-Json (Join-Path $assets 'release.json') $release
    Copy-Item -LiteralPath (Join-Path $assets 'release.json') -Destination $layout
    Write-Json (Join-Path $layout 'files.json') @(Get-DistributionFiles $layout)
    [IO.Compression.ZipFile]::CreateFromDirectory($layout, (Join-Path $assets 'Bundle.zip'), [IO.Compression.CompressionLevel]::Optimal, $true)
    Write-DistributionChecksums $assets
    return $assets
}
try {
    $hostRoot = (New-Item -ItemType Directory -Path (Join-Path $scratch 'host')).FullName
    $original = Join-Path $hostRoot 'Original.dll'
    $extra = Join-Path $hostRoot 'Unexpected.dll'
    Set-Content -LiteralPath $original -Value 'initial'
    $before = @(Get-DistributionFiles $hostRoot)
    Assert-HostFilesUnchanged $before @(Get-DistributionFiles $hostRoot)
    Set-Content -LiteralPath $extra -Value 'extra'
    $withExtra = @(Get-DistributionFiles $hostRoot)
    Expect-Rejection { Assert-HostFilesUnchanged $before $withExtra } 'Unexpected.dll'
    Expect-Rejection { Assert-HostFilesUnchanged $withExtra $before } 'Unexpected.dll'
    Set-Content -LiteralPath $original -Value 'changed'
    Expect-Rejection { Assert-HostFilesUnchanged $withExtra @(Get-DistributionFiles $hostRoot) } 'Original.dll'
    Expect-Rejection { Get-NewDistributionPath $hostRoot } '尚不存在的新目录'

    # Installer builds add files after the first checksum pass.
    Write-DistributionChecksums $hostRoot
    $added = Join-Path $hostRoot 'Added.exe'
    Set-Content -LiteralPath $added -Value 'fixture'
    Write-DistributionChecksums $hostRoot
    $sums = @(Get-Content -LiteralPath (Join-Path $hostRoot 'SHA256SUMS'))
    $expected = foreach ($file in $added, $original, $extra) {
        "$((Get-FileHash -LiteralPath $file).Hash)  $([IO.Path]::GetFileName($file))"
    }
    if (Compare-Object $expected $sums -SyncWindow 0 -CaseSensitive) { throw '重新生成的 SHA256SUMS 内容或顺序不正确。' }

    # Use entry metadata for size limits without writing hundreds of MiB on the runner.
    $entry = @{ FullName = 'a.dll'; Length = 256MB; ExternalAttributes = 0 }
    $archive = @{ Entries = @($entry) }
    Get-ZipFiles $archive '' -Plugin | Out-Null
    $archive.Entries += @{ FullName = 'b.dll'; Length = 1; ExternalAttributes = 0 }
    Expect-Rejection { Get-ZipFiles $archive '' -Plugin } '解压大小超过'
    Get-ZipFiles $archive '' | Out-Null
    $archive.Entries = @($entry) * 5001
    Expect-Rejection { Get-ZipFiles $archive '' -Plugin } '数量超过'
    $archive.Entries = @($entry)
    $entry.ExternalAttributes = 0x400
    Expect-Rejection { Get-ZipFiles $archive '' -Plugin } '链接或特殊文件'
    $entry.ExternalAttributes = 0
    foreach ($entryName in @(('x' * 241), ('a/' * 32 + 'b'))) {
        $entry.FullName = $entryName
        Expect-Rejection { Get-ZipFiles $archive '' -Plugin } '路径超限'
    }
    $archive.Entries = @(@{ FullName = 'Dir/' }, @{ FullName = 'dir/' })
    Expect-Rejection { Get-ZipFiles $archive '' -Plugin } '路径超限或重复'

    # The same independent plugin and byte boundaries as PluginManagementChecks.CheckManifestReaders.
    $utf8 = [Text.Encoding]::UTF8
    $utf16 = [Text.Encoding]::Unicode
    $bytes = $utf8.GetBytes($sample)
    Test-ManifestReaders $bytes
    Test-ManifestReaders ($utf8.GetPreamble() + $bytes)
    Test-ManifestReaders ($utf16.GetPreamble() + $utf16.GetBytes($sample))
    $limit = $utf8.GetBytes($sample.PadRight($sample.Length + 128KB - $bytes.Length))
    Test-ManifestReaders $limit
    Test-ManifestReaders ($limit + 32) '128 KiB'
    $bytes[$utf8.GetByteCount($sample.Substring(0, $sample.IndexOf($template.name)))] = 0xff
    Test-ManifestReaders $bytes '编码无效'
    foreach ($key in 'id', 'ID') {
        Test-ManifestReaders $utf8.GetBytes($sample.Insert(1, ('"' + $key + '":"Other",'))) 'JSON 字段重复'
    }
    Test-ManifestReaders $utf8.GetBytes($sample.Replace($template.id, 'CON')) '清单身份无效'
    Test-ManifestReaders $utf8.GetBytes($sample.Replace($template.version, '01.0.0')) '清单身份无效'
    Test-ManifestReaders $utf8.GetBytes($sample.Replace($template.entryAssembly, '../other.dll')) '安全的包内相对路径'
    if (@(& $readPlugins -Repository $scratch).Count -ne 0) { throw '无插件目录时应为空。' }
    foreach ($directory in @('tests/Fixture', 'Plugins/Support/bin', 'Plugins/Support/obj')) {
        $path = Join-Path $scratch $directory
        New-Item -ItemType Directory -Path $path -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $path 'ignored.csproj') -Value '<Project />'
        Write-Json (Join-Path $path 'plugin.json') @{ schemaVersion = 1; id = 'Ignored.Plugin'; version = '1.0.0' }
    }
    Set-Content -LiteralPath (Join-Path $scratch 'Plugins/Support/helper.csproj') -Value '<Project />'
    $projects = @('Plugins/Alpha/custom.csproj', 'Plugins/Beta/different.csproj', 'Plugins/Gamma/third.csproj')
    $created = 0
    foreach ($count in @(0, 1, 3)) {
        for ($i = $count - 1; $i -ge $created; $i--) {
            $project = Join-Path $scratch $projects[$i]
            New-Item -ItemType Directory -Path (Split-Path $project) | Out-Null
            Set-Content -LiteralPath $project -Value '<Project />'
            Write-Json (Join-Path (Split-Path $project) 'plugin.json') (New-TestManifest "Example.Tool$i")
        }
        $created = $count
        $selected = @(& $readPlugins -Repository $scratch)
        if ($selected.Count -ne $count) { throw "插件数量错误：$count" }
        for ($i = 0; $i -lt $count; $i++) {
            if ($selected[$i].Id -ne "Example.Tool$i" -or $selected[$i].Version -ne '1.2.3' -or
                $selected[$i].Project -ne [IO.Path]::GetFullPath((Join-Path $scratch $projects[$i]))) { throw '未按目录名排序、实际工程名或插件身份发现。' }
        }
        & $verify -AssetsDir (New-DistributionFixture "valid-$count" $count)
    }
    $extraProject = Join-Path $scratch 'Plugins/Alpha/extra.csproj'
    Set-Content -LiteralPath $extraProject -Value '<Project />'
    Expect-Rejection { & $readPlugins -Repository $scratch } '有且仅有一个 csproj'
    Remove-Item -LiteralPath $extraProject
    $firstProject = Join-Path $scratch $projects[0]
    Move-Item -LiteralPath $firstProject -Destination "$firstProject.disabled"
    Expect-Rejection { & $readPlugins -Repository $scratch } '有且仅有一个 csproj'
    Move-Item -LiteralPath "$firstProject.disabled" -Destination $firstProject
    $secondManifest = Join-Path (Split-Path (Join-Path $scratch $projects[1])) 'plugin.json'
    Write-Json $secondManifest (New-TestManifest 'example.tool0')
    Expect-Rejection { & $readPlugins -Repository $scratch } 'ID 重复'
    Write-Json $secondManifest @{ schemaVersion = 1; id = '../escape'; version = '1.2.3' }
    Expect-Rejection { & $readPlugins -Repository $scratch } '清单身份无效'
    Write-Json $secondManifest @{ schemaVersion = 1; id = 'Example.Tool1'; version = '1.2.3-beta' }
    Expect-Rejection { & $readPlugins -Repository $scratch } '清单身份无效'
    Set-Content -LiteralPath $secondManifest -Value '{broken'
    Expect-Rejection { & $readPlugins -Repository $scratch } 'JSON'
    # Limit the prompt replacement to this fixture. A broken sibling must not block a single build.
    & {
        function Read-Host { $answer }
        $answer = '1'
        $single = & $readPlugins -Repository $scratch -SelectOne
        if ($single -ne [IO.Path]::GetFullPath($firstProject)) { throw "应选择 $firstProject，实际为 $single。" }
        $answer = '2'
        $broken = & $readPlugins -Repository $scratch -SelectOne
        Expect-Rejection { & $readManifest -Path (Join-Path (Split-Path $broken) 'plugin.json') } 'JSON'
        $answer = '0'
        Expect-Rejection { & $readPlugins -Repository $scratch -SelectOne } '编号无效'
        $answer = ''
        if (& $readPlugins -Repository $scratch -SelectOne) { throw '取消后仍选中了插件。' }
    }
    $duplicateAssets = New-DistributionFixture 'duplicate' 1 -Duplicate
    & $verify -AssetsDir (New-DistributionFixture 'private-ui-extension' 1 -ExtraPaths 'Plugins/Example.Plugin0/1.2.3/Avalonia.Independent.dll')
    $sharedDll = New-DistributionFixture 'shared-ui-copy' 1 -ExtraPaths 'Plugins/Example.Plugin0/1.2.3/nested/AVALONIA.CONTROLS.DLL'
    Expect-Rejection { & $verify -AssetsDir $sharedDll } '插件夹带共享程序集'
    Expect-Rejection { & $verify -AssetsDir $duplicateAssets } '发布插件记录重复'
    $unlistedAssets = New-DistributionFixture 'unlisted' 1 -Unlisted
    Expect-Rejection { & $verify -AssetsDir $unlistedAssets } '未登记的插件文件'
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'case-mismatch' 1 -MisCasedId) } 'ID 或版本不一致'
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'manifest-name' 1 -ManifestName 'Plugin.json') } '根目录必须包含 plugin.json'
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'missing-entry' 1 -MissingEntry) } '缺少入口程序集'
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'license-sdk' 1 -ExtraPaths 'Plugins/Example.Plugin0/1.2.3/Licenses/Avalonia.Controls.dll') } '共享程序集'
    # Omit each file before creating both ZIPs and their checksums, so only the license rule can reject the package.
    $projectFiles = @{
        'TractorTool-LICENSE.txt' = 'LICENSE'
        'TractorTool-SOURCE.txt' = 'TractorTool-SOURCE.txt'
        'Plugins/Example.Plugin0/1.2.3/TractorTool-LICENSE.txt' = 'LICENSE'
        'Plugins/Example.Plugin0/1.2.3/TractorTool-SOURCE.txt' = 'TractorTool-SOURCE.txt'
    }
    & $verify -AssetsDir (New-DistributionFixture 'mpl' 1 -ProjectFiles $projectFiles)
    foreach ($missing in $projectFiles.Keys) {
        $remaining = $projectFiles.Clone()
        $remaining.Remove($missing)
        $assets = New-DistributionFixture ('mpl-missing-' + $missing.Replace('/', '-')) 1 -ProjectFiles $remaining
        Expect-Rejection { & $verify -AssetsDir $assets } ([IO.Path]::GetFileName($missing))
    }
    $mismatched = $projectFiles.Clone()
    $mismatched['TractorTool-LICENSE.txt'] = 'TractorTool-SOURCE.txt'
    $mismatched['Plugins/Example.Plugin0/1.2.3/TractorTool-LICENSE.txt'] = 'TractorTool-SOURCE.txt'
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'mpl-invalid' 1 -ProjectFiles $mismatched) } 'TractorTool-LICENSE.txt'
    # The first plugin references a recipe supplied by the second. The third requires a different version.
    $tools = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    $tools.Add('PSObject', @{ pAtH = 'upstream\bin\custom-probe.exe' })
    $tools.Add('Values', @{ path = 'values-probe.exe' })
    $tools.Add('Keys', @{ path = 'keys-probe.exe' })
    $tools.Add('Count', @{ path = 'count-probe.exe' })
    $tools.Add('RG', @{ path = 'upper-probe.exe' })
    $tools.Add('rg', @{ path = 'lower-probe.exe' })
    $tools.Add('GetEnumerator', @{ path = 'enumerator-probe.exe' })
    $download = @{ RiD = 'win-x64'; sHa256 = 'ab' * 32; ToOlS = $tools }
    $platformTest = New-TestManifest
    foreach ($platform in 'WINDOWS', 'WIN-X64') {
        $platformTest.supportedPlatforms = @($platform)
        & $readManifest -Json (ConvertTo-Json $platformTest) -TargetRuntime 'win-x64' | Out-Null
    }
    $platformTest.supportedPlatforms = @('linux-x64')
    & $readManifest -Json (ConvertTo-Json $platformTest) | Out-Null
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $platformTest) -TargetRuntime 'win-x64' } '插件不支持目标平台'
    $dependency = @{ id = 'Example.External'; version = '1.0.0' }
    $invalid = New-TestManifest
    $invalid.dependencies = @($dependency) * 33
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $invalid -Depth 8) } '清单依赖过多'
    $invalid.dependencies = @($dependency, $dependency)
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $invalid -Depth 8) } '清单依赖重复'
    $invalid.dependencies = @($dependency)
    $dependency.version = '1.0'
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $invalid -Depth 8) } '依赖标识或版本无效'
    $dependency.version = '1.0.0'
    $dependency.downloads = $null
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $invalid -Depth 8) } '依赖下载列表为空或过多'
    $dependency.downloads = @($download, $download.Clone())
    $dependency.downloads[1].rid = 'WIN-X64'
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $invalid -Depth 8) } '依赖下载平台无效或重复'
    $deps = @{
        0 = @(@{ id = 'Example.External'; version = '1.0.0' })
        1 = @(@{ ID = 'Example.External'; vErSiOn = '1.0.0'; DoWnLoAdS = @($download) })
        2 = @(@{ id = 'Example.External'; version = '2.0.0' })
    }
    # Keep the standalone packaging script in step with Contracts without loading or compiling the SDK.
    $contracts = Get-Content -LiteralPath (Join-Path $repo 'TractorTool.Contracts/PluginContracts.cs') -Raw
    if ($contracts -cnotmatch 'public static class PluginApi\s*\{\s*public const string Version\s*=\s*"(\d+\.\d+)"') {
        throw '无法读取 PluginApi.Version，不能验证打包脚本的协议边界。'
    }
    $currentApi = [version]$Matches[1]
    $ui = Get-Content -LiteralPath (Join-Path $repo 'TractorTool.UI/PluginUi.cs') -Raw
    if ($ui -cnotmatch 'public const string Version\s*=\s*"(\d+\.\d+)"') { throw '无法读取 UiApi.Version。' }
    $currentUi = [version]$Matches[1]
    $uiManifest = New-TestManifest
    $uiManifest.uiApiVersion = $currentUi.ToString()
    & $readManifest -Json (ConvertTo-Json $uiManifest) | Out-Null
    $uiManifest.uiApiVersion = "1.$($currentUi.Minor + 1)"
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $uiManifest) } 'UI API 版本无效或不受支持'
    $toolManifest = (New-TestManifest -ApiVersion '1.1') + @{ dependencies = $deps[0] }
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $toolManifest -Depth 8) } '外部依赖需要 API 1.2'
    foreach ($api in @('1.2', $currentApi.ToString())) {
        $toolManifest.apiVersion = $api
        & $readManifest -Json (ConvertTo-Json $toolManifest -Depth 8) | Out-Null
    }
    foreach ($api in @("1.$($currentApi.Minor + 1)", '1.02', '1.2.0', '1.2 ', '2.0')) {
        $toolManifest.apiVersion = $api
        Expect-Rejection { & $readManifest -Json (ConvertTo-Json $toolManifest -Depth 8) } '插件 API 版本无效或不受支持'
    }
    $consumerPath = 'Plugins/Example.Plugin0/1.2.3/tools/CUSTOM-PROBE.EXE'
    $privatePath = 'Plugins/Example.Plugin2/1.2.3/assets/custom-probe.exe'
    & $verify -AssetsDir (New-DistributionFixture 'private-tool-name' 3 -Dependencies $deps -ExtraPaths $privatePath)
    foreach ($path in @('bin/Custom-Probe.exe', $consumerPath, 'Plugins/Example.Plugin1/1.2.3/custom-probe.exe',
        'upper-probe.exe', 'lower-probe.exe', 'values-probe.exe', 'keys-probe.exe', 'count-probe.exe', 'enumerator-probe.exe')) {
        $case = 'external-' + [guid]::NewGuid().ToString('N')
        Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture $case 3 -Dependencies $deps -ExtraPaths $path) } "外部依赖文件：$path"
    }
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'host-native-cannot-exempt-tool' 3 -Dependencies $deps `
        -ExtraPaths 'custom-probe.exe' -HostNativeFiles 'runtimes/win-x64/native/custom-probe.exe') } '外部依赖文件：custom-probe.exe'

    # Native packages use the same cross-plugin reference lookup, including ordinary dictionary-key names.
    $libraries = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $libraries.Add('SDL', 'runtime/native-probe.dll')
    $libraries.Add('Values', 'values-probe.dll')
    $libraries.Add('Keys', 'keys-probe.dll')
    $libraries.Add('Count', 'count-probe.dll')
    $libraries.Add('GetEnumerator', 'enumerator-probe.dll')
    $nativeDownload = @{ rid = 'win-x64'; sha256 = 'cd' * 32; kind = 'nativeLibrary'; libraries = $libraries }
    $nativeDeps = @{
        0 = @(@{ id = 'Example.Native'; version = '1.0.0' })
        1 = @(@{ id = 'Example.Native'; version = '1.0.0'; downloads = @($nativeDownload) })
        2 = @(@{ id = 'Example.Native'; version = '2.0.0' })
    }
    & $verify -AssetsDir (New-DistributionFixture 'native-package-declaration' 3 -Dependencies $nativeDeps)
    & $verify -AssetsDir (New-DistributionFixture 'native-current-api' 3 -Dependencies $nativeDeps -ApiVersion '1.9')
    & $verify -AssetsDir (New-DistributionFixture 'native-archive-api' 3 -Dependencies $nativeDeps -ApiVersion '1.11')
    & $verify -AssetsDir (New-DistributionFixture 'unrelated-private-native' 3 -Dependencies $nativeDeps `
        -ExtraPaths 'Plugins/Example.Plugin2/1.2.3/native-probe.dll')
    foreach ($path in @('native-probe.dll', 'Plugins/Example.Plugin0/1.2.3/native/NATIVE-PROBE.DLL',
        'Plugins/Example.Plugin1/1.2.3/native-probe.dll', 'values-probe.dll', 'keys-probe.dll', 'count-probe.dll', 'enumerator-probe.dll')) {
        $case = 'external-native-' + [guid]::NewGuid().ToString('N')
        Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture $case 3 -Dependencies $nativeDeps -ExtraPaths $path) } "外部依赖文件：$path"
    }
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'native-old-api' 3 -Dependencies $nativeDeps -ApiVersion '1.7') } '原生运行库需要 API 1.8'
    $badNativeDeps = @{ 0 = @(@{ id = 'Example.Native'; version = '1.0.0'; downloads = @(@{
        rid = 'win-x64'; sha256 = 'cd' * 32; kind = 'nativeLibrary'; libraries = @{ entry = '../foo.dll' }
    }) }) }
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'native-unsafe-path' 1 -Dependencies $badNativeDeps) } '安全的包内相对路径：../foo.dll'

    $archiveDownload = @{
        rid = 'win-x64'; kind = 'nativeLibrary'; sourceKind = 'pythonIndex'; source = 'https://pypi.org/simple/'
        libraries = @{ entry = 'bin/archive-entry.dll' }
        ArChIvEs = @(
            @{ url = 'https://files.pythonhosted.org/packages/first.whl'; sha256 = '12' * 32; files = @{
                'wheel/entry.dll' = 'bin/archive-entry.dll'; 'wheel/helper.dll' = 'bin/archive-helper.dll'
                'wheel/config.json' = 'share/runtime/config.json'; 'wheel/LICENSE' = 'LICENSE'
            } },
            @{ url = 'https://files.pythonhosted.org/packages/second.whl'; sha256 = '34' * 32; files = @{ 'wheel/module.dll' = 'lib/archive-module.dll' } }
        )
    }
    $archiveDeps = @{ 0 = @(@{ id = 'Example.Archives'; version = '1.0.0'; downloads = @($archiveDownload) }) }
    $archiveManifest = (New-TestManifest -ApiVersion '1.11') + @{ dependencies = $archiveDeps[0] }
    $projected = & $readManifest -Json (ConvertTo-Json $archiveManifest -Depth 10)
    $projectedDownload = $projected.Dependencies[0].Downloads[0]
    if ($projectedDownload.SourceKind -cne 'pythonIndex' -or $projectedDownload.Source -cne 'https://pypi.org/simple/' -or
        $projectedDownload.Archives.Count -ne 2 -or $projectedDownload.Archives[1].Sha256 -cne ('34' * 32) -or
        $projectedDownload.Archives[0].Url.AbsoluteUri -cne $archiveDownload.Archives[0].url -or
        $projectedDownload.Archives[0].Files['wheel/config.json'] -cne 'share/runtime/config.json') { throw '多归档的来源、摘要或映射在投影中丢失。' }
    & $verify -AssetsDir (New-DistributionFixture 'archive-declaration' 1 -Dependencies $archiveDeps -ApiVersion '1.11')
    & $verify -AssetsDir (New-DistributionFixture 'archive-supplemental-license' 1 -Dependencies $archiveDeps -ApiVersion '1.11' `
        -ExtraPaths @('Plugins/Example.Plugin0/1.2.3/Licenses/Supplement/LICENSE', 'Licenses/Supplement/LICENSE'))
    foreach ($path in @('archive-helper.dll', 'Plugins/Example.Plugin0/1.2.3/Native/ARCHIVE-MODULE.DLL',
        'Plugins/Example.Plugin0/1.2.3/Native/helper.dll', 'Plugins/Example.Plugin0/1.2.3/share/runtime/config.json',
        'Plugins/Example.Plugin0/1.2.3/LICENSE', 'share/runtime/config.json')) {
        Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture ('archive-payload-' + [guid]::NewGuid().ToString('N')) 1 `
            -Dependencies $archiveDeps -ApiVersion '1.11' -ExtraPaths $path) } "外部依赖文件：$path"
    }
    foreach ($entry in @('bin/missing.dll', 'BIN/archive-entry.dll')) {
        $archiveDownload.libraries.entry = $entry
        Expect-Rejection { & $readManifest -Json (ConvertTo-Json $archiveManifest -Depth 10) } '入口未包含在归档映射'
    }
    $archiveDownload.libraries.entry = 'bin/archive-entry.dll'
    $archiveDownload.Archives[1].url = $archiveDownload.Archives[0].url
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $archiveManifest -Depth 10) } '固定 HTTPS ZIP/wheel 地址'
    $archiveDownload.Archives[1].url = 'https://files.pythonhosted.org/packages/second.whl'
    $savedMappings = $archiveDownload.Archives[1].files
    foreach ($mapping in @(
        @{ 'wheel/module.dll' = 'BIN/module.dll' },
        @{ 'wheel/module.dll' = 'bin/archive-entry.dll/child.dll' },
        @{ 'wheel/module.dll' = 'bin' }
    )) {
        $archiveDownload.Archives[1].files = $mapping
        Expect-Rejection { & $readManifest -Json (ConvertTo-Json $archiveManifest -Depth 10) } '归档'
    }
    $duplicateEntries = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $duplicateEntries.Add('wheel/module.dll', 'lib/first.dll')
    $duplicateEntries.Add('wheel/MODULE.dll', 'lib/second.dll')
    $archiveDownload.Archives[1].files = $duplicateEntries
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $archiveManifest -Depth 10) } '独立目标路径'
    $archiveDownload.Archives[1].files = $savedMappings
    $savedArchives = $archiveDownload.Archives
    $archiveDownload.Archives = @()
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $archiveManifest -Depth 10) } '单 ZIP 依赖必须使用 GitHub 来源'
    $archiveDownload.Archives = $savedArchives
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'archive-old-api' 1 -Dependencies $archiveDeps -ApiVersion '1.10') } '组合归档需要 API 1.11'
    $archiveDownload.Archives[0].url = 'https://pypi.org/packages/first.whl'
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $archiveManifest -Depth 10) } '不属于声明来源'
    $archiveDownload.Archives[0].url = 'https://files.pythonhosted.org/packages/first.whl'
    $archiveDownload.Archives[1].sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes('Fixture payload')))
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'archive-second-hash' 1 -Dependencies $archiveDeps -ApiVersion '1.11' `
        -ExtraPaths 'renamed-wheel.bin') } '外部下载归档：renamed-wheel.bin'

    # A declared host native asset may coexist at the host root, but not in its consumer plugin or a nested folder.
    $skiaDownload = @{ rid = 'win-x64'; sha256 = 'ef' * 32; kind = 'nativeLibrary'; libraries = @{ skia = 'libSkiaSharp.dll' } }
    $skiaDeps = @{ 0 = @(@{ id = 'Example.Skia'; version = '1.0.0'; downloads = @($skiaDownload) }) }
    $skiaAsset = 'runtimes/win-x64/native/libSkiaSharp.dll'
    & $verify -AssetsDir (New-DistributionFixture 'host-owned-native' 1 -Dependencies $skiaDeps `
        -ExtraPaths 'libSkiaSharp.dll' -HostNativeFiles $skiaAsset)
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'unknown-host-native' 1 -Dependencies $skiaDeps `
        -ExtraPaths 'libSkiaSharp.dll') } '外部依赖文件：libSkiaSharp.dll'
    foreach ($path in @('Plugins/Example.Plugin0/1.2.3/libSkiaSharp.dll', 'nested/libSkiaSharp.dll')) {
        $case = 'host-native-copy-' + [guid]::NewGuid().ToString('N')
        Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture $case 1 -Dependencies $skiaDeps `
            -ExtraPaths @('libSkiaSharp.dll', $path) -HostNativeFiles $skiaAsset) } "外部依赖文件：$path"
    }
    $skiaDownload.sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes('Fixture payload')))
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'host-native-cannot-exempt-archive' 1 -Dependencies $skiaDeps `
        -ExtraPaths 'libSkiaSharp.dll' -HostNativeFiles $skiaAsset) } '外部下载归档：libSkiaSharp.dll'

    $download.sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes('Fixture payload')))
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'renamed-archive' 3 -Dependencies $deps -ExtraPaths 'other.bin') } '外部下载归档：other.bin'
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'package-store' 0 -ExtraPaths 'Packages/unknown/receipt.json') } '混入用户数据'

    # Lock inputs are plugin files, while interpreters and installed environments stay outside the distribution.
    $projectText = "[project]`nname = 'fixture'`nversion = '1.0.0'`n"
    $lockText = "version = 1`nrevision = 5`n"
    $pythonDeclaration = @{
        id = 'worker'; pythonVersion = '3.13.18'; project = 'Python/pyproject.toml'; lock = 'Python/uv.lock'
        projectSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($projectText)))
        lockSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($lockText)))
        source = 'https://pypi.org/simple/'
    }
    $pythonDeclarations = @{ 0 = @($pythonDeclaration) }
    $pythonInputs = @{ 'Python/pyproject.toml' = $projectText; 'Python/uv.lock' = $lockText }
    & $verify -AssetsDir (New-DistributionFixture 'python-locked-inputs' 1 -ApiVersion '1.9' -PythonEnvironments $pythonDeclarations -PythonInputs $pythonInputs)
    foreach ($payload in @('Python/.venv/pyvenv.cfg', 'Python/runtime/PYTHON.EXE', 'Python/tools/uv.exe')) {
        Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture ('python-installed-' + [guid]::NewGuid().ToString('N')) 1 `
            -ApiVersion '1.9' -PythonEnvironments $pythonDeclarations -PythonInputs $pythonInputs -ExtraPaths "Plugins/Example.Plugin0/1.2.3/$payload") } '不能携带受管理解释器'
    }
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'python-missing-lock' 1 -ApiVersion '1.9' -PythonEnvironments $pythonDeclarations `
        -PythonInputs @{ 'Python/pyproject.toml' = $projectText }) } '环境项目或锁文件缺失'
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'python-mutated-lock' 1 -ApiVersion '1.9' -PythonEnvironments $pythonDeclarations `
        -PythonInputs @{ 'Python/pyproject.toml' = $projectText; 'Python/uv.lock' = $lockText + '# changed' }) } '环境项目或锁文件缺失'
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'python-old-api' 1 -ApiVersion '1.8' -PythonEnvironments $pythonDeclarations -PythonInputs $pythonInputs) } 'Python 环境需要 API 1.9'
    $pythonManifest = (New-TestManifest -ApiVersion '1.9') + @{ pythonEnvironments = @($pythonDeclaration) }
    $pythonDeclaration.project = '../pyproject.toml'
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $pythonManifest -Depth 8) } '安全的包内相对路径'
    $pythonDeclaration.project = 'Python/pyproject.toml'
    $pythonDeclaration.source = 'https://user:secret@pypi.org/simple/'
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $pythonManifest -Depth 8) } 'HTTPS Simple API'
    $pythonDeclaration.source = 'https://pypi.org/simple/'
    $pythonManifest.pythonEnvironments += @($pythonDeclaration.Clone())
    $pythonManifest.pythonEnvironments[1].id = 'WORKER'
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $pythonManifest -Depth 8) } '标识无效或重复'
    $nodeProject = '{"name":"fixture","version":"1.0.0"}'
    $nodeLock = "lockfileVersion: '9.0'"
    $nodeDeclaration = @{
        id = 'worker'; nodeVersion = '24.22.3'; project = 'Node/package.json'; lock = 'Node/pnpm-lock.yaml'
        projectSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($nodeProject)))
        lockSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($nodeLock)))
        source = 'https://registry.npmjs.org/'
    }
    $nodeDeclarations = @{ 0 = @($nodeDeclaration) }
    $nodeInputs = @{ 'Node/package.json' = $nodeProject; 'Node/pnpm-lock.yaml' = $nodeLock }
    $mixedAssets = New-DistributionFixture 'mixed-language-native-inputs' 1 -ApiVersion '1.10' `
        -Dependencies @{ 0 = $nativeDeps[1] } -PythonEnvironments $pythonDeclarations -PythonInputs $pythonInputs `
        -NodeEnvironments $nodeDeclarations -NodeInputs $nodeInputs
    $mixedSource = Join-Path (Split-Path $mixedAssets) 'Bundle/Plugins/Example.Plugin0/1.2.3'
    $mixedBuilt = Join-Path $scratch 'mixed-built'
    Copy-Item -LiteralPath $mixedSource -Destination $mixedBuilt -Recurse
    $caller = Join-Path $scratch 'mixed-caller'
    New-Item -ItemType Directory -Path $caller | Out-Null
    Push-Location -LiteralPath $caller
    try {
        & $readManifest -Path (Join-Path $mixedSource 'plugin.json') | Out-Null
        & $readManifest -Path (Join-Path $mixedBuilt 'plugin.json') | Out-Null
        [IO.File]::WriteAllText((Join-Path $mixedBuilt 'Node/pnpm-lock.yaml'), 'changed build output')
        Expect-Rejection { & $readManifest -Path (Join-Path $mixedBuilt 'plugin.json') } 'SHA256'
        & $readManifest -Path (Join-Path $mixedSource 'plugin.json') | Out-Null
    } finally { Pop-Location }
    & $verify -AssetsDir (New-DistributionFixture 'node-locked-inputs' 1 -ApiVersion '1.10' -NodeEnvironments $nodeDeclarations -NodeInputs $nodeInputs)
    & $verify -AssetsDir (New-DistributionFixture 'python-current-api' 1 -ApiVersion '1.11' -PythonEnvironments $pythonDeclarations -PythonInputs $pythonInputs)
    & $verify -AssetsDir (New-DistributionFixture 'node-current-api' 1 -ApiVersion '1.11' -NodeEnvironments $nodeDeclarations -NodeInputs $nodeInputs)
    foreach ($payload in @('Node/runtime/NODE.EXE', 'Node/pnpm/pnpm.cjs', 'Node/node_modules/package/index.js')) {
        Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture ('node-installed-' + [guid]::NewGuid().ToString('N')) 1 `
            -ApiVersion '1.10' -NodeEnvironments $nodeDeclarations -NodeInputs $nodeInputs -ExtraPaths "Plugins/Example.Plugin0/1.2.3/$payload") } '不能携带受管理 Node'
    }
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'node-old-api' 1 -ApiVersion '1.9' -NodeEnvironments $nodeDeclarations -NodeInputs $nodeInputs) } 'Node 环境需要 API 1.10'
    Expect-Rejection { & $verify -AssetsDir (New-DistributionFixture 'node-missing-lock' 1 -ApiVersion '1.10' -NodeEnvironments $nodeDeclarations `
        -NodeInputs @{ 'Node/package.json' = $nodeProject }) } '环境项目或锁文件缺失'
    $nodeManifest = (New-TestManifest -ApiVersion '1.10') + @{ nodeEnvironments = @($nodeDeclaration) }
    $nodeDeclaration.source = 'https://user:secret@registry.npmjs.org/'
    Expect-Rejection { & $readManifest -Json (ConvertTo-Json $nodeManifest -Depth 8) } '公开的 HTTPS 地址'
    Write-Output '随包插件自动发现与 ZIP 静态回归通过；未编译或运行应用。'
} finally {
    $resolved = [IO.Path]::GetFullPath($scratch)
    if ([IO.Path]::GetDirectoryName($resolved) -ne $tempParent -or
        [IO.Path]::GetFileName($resolved) -notmatch '^TractorTool-distribution-checks-[0-9a-f]{32}$') { throw '拒绝清理临时测试目录以外的路径。' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
