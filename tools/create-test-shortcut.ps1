#requires -version 5.1
<#
.SYNOPSIS
    Drops a double-click shortcut to the latest Debug build in the repo root.

.DESCRIPTION
    Called by the CreateRootTestShortcut target after Debug builds. A missing
    icon is not fatal: the shortcut then uses the executable's own icon.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ExePath,

    [Parameter(Mandatory = $true)]
    [string]$ShortcutPath,

    [string]$IconPath
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $ExePath)) {
    Write-Warning "Executable not found, shortcut not created: $ExePath"
    exit 0
}

$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($ShortcutPath)
$shortcut.TargetPath = $ExePath
$shortcut.WorkingDirectory = Split-Path -Parent $ExePath
$shortcut.Description = 'BMTB FiveM DLSS 5 Installer (Debug build)'

if ($IconPath -and (Test-Path -LiteralPath $IconPath)) {
    $shortcut.IconLocation = "$IconPath,0"
}

$shortcut.Save()
Write-Host "Test shortcut updated: $ShortcutPath"
