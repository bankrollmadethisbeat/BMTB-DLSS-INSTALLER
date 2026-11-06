# Launches the Debug build and captures the window to a PNG so the UI can be
# reviewed without a person having to describe what is on screen.
# Development helper only; not shipped with the installer.

[CmdletBinding()]
param(
    [string]$Out = "$env:TEMP\bmtb-ui.png",
    [int]$WaitSeconds = 6,
    [switch]$KeepRunning
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'BMTB.FiveMDLSSInstaller\bin\Debug\net8.0-windows\win-x64\BMTB_FiveM_DLSS5_Installer.exe'

if (-not (Test-Path $exe)) {
    throw "Debug build not found. Run: dotnet build BMTB.FiveMDLSSInstaller -c Debug"
}

Add-Type -AssemblyName System.Drawing

if (-not ('WinCap' -as [type])) {
    Add-Type -ReferencedAssemblies System.Drawing, System.Drawing.Primitives @"
using System;
using System.Drawing;
using System.Runtime.InteropServices;

public class WinCap {
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);

  // PW_RENDERFULLCONTENT captures the window even when it is behind another one.
  public static Bitmap Capture(IntPtr h) {
    RECT r; GetWindowRect(h, out r);
    var bmp = new Bitmap(r.Right - r.Left, r.Bottom - r.Top);
    using (var g = Graphics.FromImage(bmp)) {
      IntPtr hdc = g.GetHdc();
      PrintWindow(h, hdc, 2);
      g.ReleaseHdc(hdc);
    }
    return bmp;
  }
}
"@
}

Get-Process BMTB_FiveM_DLSS5_Installer -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$started = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds $WaitSeconds

# Re-query the process: the handle from Start-Process is not always populated.
$proc = Get-Process -Id $started.Id -ErrorAction SilentlyContinue
if (-not $proc) {
    throw "The installer exited with code $($started.ExitCode) before it could be captured."
}

$handle = $proc.MainWindowHandle
$deadline = (Get-Date).AddSeconds(10)
while ($handle -eq [IntPtr]::Zero -and (Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 500
    $proc = Get-Process -Id $started.Id -ErrorAction SilentlyContinue
    if (-not $proc) { throw 'The installer exited while waiting for its window.' }
    $handle = $proc.MainWindowHandle
}

if ($handle -eq [IntPtr]::Zero) {
    throw 'The installer never created a window. Check the log under %LOCALAPPDATA%\BMTB.'
}

$bmp = [WinCap]::Capture($handle)
$bmp.Save($Out)
$size = "$($bmp.Width)x$($bmp.Height)"
$bmp.Dispose()

if (-not $KeepRunning) {
    Stop-Process -Id $started.Id -Force -ErrorAction SilentlyContinue
}

Write-Host "Captured $size to $Out"
