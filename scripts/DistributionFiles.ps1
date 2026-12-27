function New-LocalPublishPath {
    $name = 'local-publish-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,6)
    Join-Path (Split-Path $PSScriptRoot) "artifacts/$name"
}

function Get-NewDistributionPath([string]$OutputPath) {
    $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
    if (Test-Path -LiteralPath $path) { throw "输出目录必须是尚不存在的新目录：$path" }
    for ($ancestor = Split-Path $path; $ancestor; $ancestor = Split-Path $ancestor) {
        if ((Test-Path -LiteralPath $ancestor) -and ((Get-Item -LiteralPath $ancestor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "输出目录不能经过目录链接：$ancestor"
        }
    }
    $path
}

function Write-DistributionChecksums([string]$Directory) {
    Get-ChildItem -LiteralPath $Directory -File | Where-Object Name -ne 'SHA256SUMS' | Sort-Object Name | ForEach-Object {
        '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash, $_.Name
    } | Set-Content -LiteralPath (Join-Path $Directory 'SHA256SUMS') -Encoding ascii
}

# One inventory for host isolation checks and the final files.json.
function Get-DistributionFiles([string]$Root) {
    foreach ($file in Get-ChildItem -LiteralPath $Root -Force -Recurse -File | Sort-Object FullName) {
        [pscustomobject]@{
            path = [IO.Path]::GetRelativePath($Root, $file.FullName).Replace('\', '/')
            size = $file.Length
            sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        }
    }
}

function Assert-HostFilesUnchanged([object[]]$Before, [object[]]$After) {
    $difference = Compare-Object $Before $After -Property path, sha256 -CaseSensitive
    if ($difference) { throw "宿主文件发生变化：$(($difference.path | Sort-Object -Unique -CaseSensitive) -join '、')" }
}
