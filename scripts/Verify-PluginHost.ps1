param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DistributionFiles.ps1')
$repo = Split-Path -Parent $PSScriptRoot
$run = Join-Path $repo ('artifacts/plugin-host-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,6))
$publish = Join-Path $run 'host'
New-Item -ItemType Directory -Path $run -Force | Out-Null
function Invoke-Recorded([string]$Name, [scriptblock]$Action) {
    & $Action 2>&1 | Tee-Object -FilePath (Join-Path $run ($Name + '.txt'))
    if ($LASTEXITCODE -ne 0) { throw "$Name failed: $LASTEXITCODE" }
}
function Write-HostHashes($Files, [string]$Phase) {
    $Files | ForEach-Object {
        [pscustomobject]@{ Path = $_.path.Replace('/', [IO.Path]::DirectorySeparatorChar); SHA256 = $_.sha256 }
    } | ConvertTo-Json | Set-Content (Join-Path $run "host-hashes-$Phase.json")
}
Invoke-Recorded 'sdk' { dotnet --version }
Invoke-Recorded 'runtimes' { dotnet --list-runtimes }
Invoke-Recorded 'build' { dotnet build (Join-Path $repo 'tests/TractorTool.Checks/TractorTool.Checks.csproj') -c $Configuration -m:1 -nr:false -p:UseSharedCompilation=false }
Invoke-Recorded 'core-checks' { dotnet run --project (Join-Path $repo 'tests/TractorTool.Checks') -c $Configuration --no-build }
& (Join-Path $PSScriptRoot 'Publish-Host.ps1') -Output $publish -Configuration $Configuration 2>&1 | Tee-Object (Join-Path $run 'publish.txt')
$before = @(Get-DistributionFiles $publish)
Write-HostHashes $before 'before'
# Local development may have built the plugin already. Rebuild using ONLY the published SDK after hashing the host.
$pluginPackage = Join-Path $run 'plugin-build'
# This fixture intentionally has no MVVM dependency; exercise the same packaging entry as real plugins.
Invoke-Recorded 'plugin-build' { & (Join-Path $PSScriptRoot 'Build-Plugin.ps1') -Project (Join-Path $repo 'tests/IndependentPlugin/IndependentPlugin.csproj') -HostSdkDir $publish -Output $pluginPackage }
$pluginOutput = Join-Path $pluginPackage 'files'
$pluginManifest = & (Join-Path $PSScriptRoot 'Read-PluginManifest.ps1') -Path (Join-Path $pluginOutput 'plugin.json')
$installPath = "Plugins/$($pluginManifest.id)/$($pluginManifest.version)"
$install = Join-Path $publish $installPath
$pluginFiles = @(Get-DistributionFiles $pluginOutput)
foreach ($file in $pluginFiles) { $file.path = "$installPath/$($file.path)" }
New-Item -ItemType Directory -Path $install -Force | Out-Null
Get-ChildItem -LiteralPath $pluginOutput -Force | Copy-Item -Destination $install -Recurse -Force
Invoke-Recorded 'integration-build' { dotnet build (Join-Path $repo 'tests/TractorTool.IntegrationChecks/TractorTool.IntegrationChecks.csproj') -t:Rebuild -c $Configuration -m:1 -nr:false -p:UseSharedCompilation=false "-p:HostSdkDir=$publish" }
Invoke-Recorded 'integration-checks' { dotnet run --project (Join-Path $repo 'tests/TractorTool.IntegrationChecks') -c $Configuration --no-build -- $publish (Join-Path $run 'integration') }
$after = @(Get-DistributionFiles $publish)
Write-HostHashes ($after | Where-Object { $_.path -cnotin $pluginFiles.path }) 'after'
Assert-HostFilesUnchanged ($before + $pluginFiles) $after
"PASS: all $($before.Count) published host files unchanged after independent plugin build/install/test." | Tee-Object (Join-Path $run 'hash-result.txt')
"Evidence: $run"
"UI command: & '$publish/TractorTool.exe' --profile-root '$run/ui-profile'"
