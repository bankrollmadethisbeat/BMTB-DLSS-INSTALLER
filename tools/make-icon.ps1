#requires -version 5.1
<#
.SYNOPSIS
    Produces Assets\BMTB.png and Assets\BMTB.ico from the source BMTB artwork.

.DESCRIPTION
    The ICO holds PNG-compressed frames at 16/24/32/48/64/128/256 pixels so the
    executable looks correct everywhere from the taskbar to large icon view.
    Missing artwork is not fatal for the build: the app falls back to text branding.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$SourceImage
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

if (-not (Test-Path -LiteralPath $SourceImage)) {
    throw "Source image not found: $SourceImage"
}

$projectRoot = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $projectRoot 'BMTB.FiveMDLSSInstaller\Assets'
New-Item -ItemType Directory -Path $assets -Force | Out-Null

$pngPath = Join-Path $assets 'BMTB.png'
$icoPath = Join-Path $assets 'BMTB.ico'

$source = [System.Drawing.Image]::FromFile((Resolve-Path -LiteralPath $SourceImage).Path)

function New-ResizedPng {
    param([System.Drawing.Image]$Image, [int]$Size)

    $bitmap = New-Object System.Drawing.Bitmap($Size, $Size)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $graphics.Clear([System.Drawing.Color]::Transparent)
        $graphics.DrawImage($Image, 0, 0, $Size, $Size)
    }
    finally {
        $graphics.Dispose()
    }

    $stream = New-Object System.IO.MemoryStream
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    return $stream.ToArray()
}

try {
    # Square PNG used by the window header and title bar.
    [System.IO.File]::WriteAllBytes($pngPath, (New-ResizedPng -Image $source -Size 512))
    Write-Host "PNG written: $pngPath" -ForegroundColor Green

    $sizes = @(16, 24, 32, 48, 64, 128, 256)
    $frames = @()
    foreach ($size in $sizes) {
        $frames += [pscustomobject]@{ Size = $size; Data = (New-ResizedPng -Image $source -Size $size) }
    }

    $stream = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter($stream)
    try {
        $writer.Write([uint16]0)                 # reserved
        $writer.Write([uint16]1)                 # type: icon
        $writer.Write([uint16]$frames.Count)

        $offset = 6 + (16 * $frames.Count)
        foreach ($frame in $frames) {
            $dimension = if ($frame.Size -ge 256) { 0 } else { $frame.Size }
            $writer.Write([byte]$dimension)      # width
            $writer.Write([byte]$dimension)      # height
            $writer.Write([byte]0)               # palette colours
            $writer.Write([byte]0)               # reserved
            $writer.Write([uint16]1)             # colour planes
            $writer.Write([uint16]32)            # bits per pixel
            $writer.Write([uint32]$frame.Data.Length)
            $writer.Write([uint32]$offset)
            $offset += $frame.Data.Length
        }

        $writer.Flush()

        # Written straight to the stream: BinaryWriter.Write(byte[]) does not bind
        # reliably from PowerShell.
        foreach ($frame in $frames) {
            $bytes = [byte[]]$frame.Data
            $stream.Write($bytes, 0, $bytes.Length)
        }

        $stream.Flush()
        [System.IO.File]::WriteAllBytes($icoPath, $stream.ToArray())
    }
    finally {
        $writer.Dispose()
    }

    Write-Host "ICO written: $icoPath ($($frames.Count) frames)" -ForegroundColor Green
}
finally {
    $source.Dispose()
}
