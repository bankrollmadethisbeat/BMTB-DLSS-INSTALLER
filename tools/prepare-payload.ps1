#requires -version 5.1
<#
.SYNOPSIS
    Extracts the DLSS packages into Resources\Payload and writes hashes.json.

.DESCRIPTION
    The installer embeds individual files, never the original ZIPs. Files that are
    byte-identical in both packages go to Payload\Common; the rest go to the
    per-GPU folders (in practice only nvngx_dlssnr.dll).

    Re-run this after replacing a package. The build embeds whatever is on disk.

.PARAMETER Force
    Rewrites files that already exist with a matching hash.
#>
[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $PSScriptRoot
$sourceRoot = Split-Path -Parent $projectRoot
$payloadRoot = Join-Path $projectRoot 'BMTB.FiveMDLSSInstaller\Resources\Payload'

$packages = [ordered]@{
    'RTX20_30_40' = Join-Path $sourceRoot 'RTX 20xx-30xx-40xx Series FiveM DLSS 5\plugins'
    'RTX50'       = Join-Path $sourceRoot 'RTX 50xx Series FiveM DLSS 5\plugins'
}

# Housekeeping files that must never reach a user's FiveM folder.
$excludedNames = @('desktop.ini', 'Thumbs.db', 'Tutorial Install.txt')

foreach ($entry in $packages.GetEnumerator()) {
    if (-not (Test-Path -LiteralPath $entry.Value)) {
        throw "Package source not found: $($entry.Value)"
    }
}

function Get-PayloadFiles {
    param([string]$Root)

    $map = @{}

    Get-ChildItem -LiteralPath $Root -Recurse -File | ForEach-Object {
        if ($excludedNames -contains $_.Name) { return }

        $relative = $_.FullName.Substring($Root.Length).TrimStart('\', '/').Replace('\', '/')
        $map[$relative] = [pscustomobject]@{
            RelativePath = $relative
            FullPath     = $_.FullName
            Length       = $_.Length
            Sha256       = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        }
    }

    return $map
}

Write-Host 'Hashing package sources...' -ForegroundColor Cyan

$hashed = [ordered]@{}
foreach ($entry in $packages.GetEnumerator()) {
    Write-Host "  $($entry.Key)" -NoNewline
    $hashed[$entry.Key] = Get-PayloadFiles -Root $entry.Value
    Write-Host " -> $($hashed[$entry.Key].Count) file(s)"
}

$packageNames = @($packages.Keys)
$first = $hashed[$packageNames[0]]
$second = $hashed[$packageNames[1]]

$allPaths = @($first.Keys) + @($second.Keys) | Sort-Object -Unique

$common = [ordered]@{}
$perPackage = [ordered]@{}
foreach ($name in $packageNames) { $perPackage[$name] = [ordered]@{} }

foreach ($relative in $allPaths) {
    $inFirst = $first[$relative]
    $inSecond = $second[$relative]

    if ($inFirst -and $inSecond -and $inFirst.Sha256 -eq $inSecond.Sha256) {
        $common[$relative] = $inFirst
    }
    else {
        if ($inFirst) { $perPackage[$packageNames[0]][$relative] = $inFirst }
        if ($inSecond) { $perPackage[$packageNames[1]][$relative] = $inSecond }
    }
}

# Empty folders ReShade still expects to find.
$directories = New-Object System.Collections.Generic.List[string]
foreach ($entry in $packages.GetEnumerator()) {
    Get-ChildItem -LiteralPath $entry.Value -Recurse -Directory | ForEach-Object {
        $relative = $_.FullName.Substring($entry.Value.Length).TrimStart('\', '/').Replace('\', '/')
        if (-not $directories.Contains($relative)) { $directories.Add($relative) | Out-Null }
    }
}

function Copy-PayloadFile {
    param([pscustomobject]$File, [string]$TargetRoot)

    $target = Join-Path $TargetRoot ($File.RelativePath -replace '/', '\')
    $targetDirectory = Split-Path -Parent $target
    if (-not (Test-Path -LiteralPath $targetDirectory)) {
        New-Item -ItemType Directory -Path $targetDirectory -Force | Out-Null
    }

    if ((Test-Path -LiteralPath $target) -and -not $Force) {
        $existing = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
        if ($existing -eq $File.Sha256) {
            Write-Host "  = $($File.RelativePath)" -ForegroundColor DarkGray
            return
        }
    }

    Copy-Item -LiteralPath $File.FullPath -Destination $target -Force
    Write-Host "  + $($File.RelativePath)" -ForegroundColor Green
}

Write-Host ''
Write-Host "Writing payload to $payloadRoot" -ForegroundColor Cyan

New-Item -ItemType Directory -Path $payloadRoot -Force | Out-Null

Write-Host 'Common:'
foreach ($file in $common.Values) {
    Copy-PayloadFile -File $file -TargetRoot (Join-Path $payloadRoot 'Common')
}

foreach ($name in $packageNames) {
    if ($perPackage[$name].Count -eq 0) { continue }

    Write-Host "$name (GPU specific):"
    foreach ($file in $perPackage[$name].Values) {
        Copy-PayloadFile -File $file -TargetRoot (Join-Path $payloadRoot $name)
    }
}

# hashes.json: the manifest the installer verifies every copied file against.
$manifest = [ordered]@{}
$manifest['Common'] = [ordered]@{}
foreach ($file in $common.Values) { $manifest['Common'][$file.RelativePath] = $file.Sha256 }

foreach ($name in $packageNames) {
    $manifest[$name] = [ordered]@{}
    foreach ($file in $perPackage[$name].Values) { $manifest[$name][$file.RelativePath] = $file.Sha256 }
}

$manifest['directories'] = @($directories | Sort-Object)

$manifestPath = Join-Path $payloadRoot 'hashes.json'
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding UTF8

$totalBytes = ($common.Values | Measure-Object -Property Length -Sum).Sum
foreach ($name in $packageNames) {
    $totalBytes += ($perPackage[$name].Values | Measure-Object -Property Length -Sum).Sum
}

Write-Host ''
Write-Host "hashes.json written: $manifestPath" -ForegroundColor Cyan
Write-Host ("Payload size: {0:N1} MB" -f ($totalBytes / 1MB)) -ForegroundColor Cyan
Write-Host 'Done.' -ForegroundColor Green
