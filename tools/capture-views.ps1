# Drives the Debug build through UI Automation and captures each overlay to a PNG,
# so the whole UI can be reviewed without clicking through it by hand.
# Development helper only; not shipped with the installer.

[CmdletBinding()]
param(
    [string]$OutDir = "$env:TEMP\bmtb-views",
    [string[]]$Only,
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root "BMTB.FiveMDLSSInstaller\bin\$Configuration\net8.0-windows\win-x64\BMTB_FiveM_DLSS5_Installer.exe"

if (-not (Test-Path $exe)) {
    throw "$Configuration build not found. Run: dotnet build BMTB.FiveMDLSSInstaller\BMTB.FiveMDLSSInstaller.csproj -c $Configuration"
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

Add-Type -AssemblyName System.Drawing, UIAutomationClient, UIAutomationTypes

if (-not ('WinCap' -as [type])) {
    Add-Type -ReferencedAssemblies System.Drawing, System.Drawing.Primitives @"
using System;
using System.Drawing;
using System.Runtime.InteropServices;

public class WinCap {
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);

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

function Start-Installer {
    Get-Process BMTB_FiveM_DLSS5_Installer -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 400

    $started = Start-Process -FilePath $exe -PassThru
    $deadline = (Get-Date).AddSeconds(20)
    $handle = [IntPtr]::Zero

    while ($handle -eq [IntPtr]::Zero -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
        $p = Get-Process -Id $started.Id -ErrorAction SilentlyContinue
        if (-not $p) { throw 'The installer exited before showing a window.' }
        $handle = $p.MainWindowHandle
    }

    if ($handle -eq [IntPtr]::Zero) { throw 'The installer never created a window.' }

    # Let detection and the health check settle before touching anything.
    Start-Sleep -Seconds 4

    [pscustomobject]@{
        Process = $started
        Handle  = $handle
        Root    = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    }
}

function Invoke-ByName {
    param($Root, [string]$Name)

    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $Name)

    $element = $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if (-not $element) { throw "No element named '$Name' is visible." }

    $pattern = $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $pattern.Invoke()
    Start-Sleep -Milliseconds 900
}

function Save-Shot {
    param($Handle, [string]$Name)

    $bmp = [WinCap]::Capture($Handle)
    $path = Join-Path $OutDir "$Name.png"
    $bmp.Save($path)
    $bmp.Dispose()
    Write-Host "  saved $Name.png"
}

# Each view gets a fresh process so one broken overlay cannot cascade.
$views = [ordered]@{
    'dashboard'      = @()
    'about'          = @('About')
    'advanced'       = @('Advanced tools')
    'package-picker' = @('Change Package')
    # Test library only: launcher filter chips.
    'library-other'  = @('Other')
    'library-xbox'   = @('Xbox')
}

foreach ($name in $views.Keys) {
    if ($Only -and $name -notin $Only) { continue }

    Write-Host "$name..."
    $app = $null
    try {
        $app = Start-Installer
        foreach ($step in $views[$name]) { Invoke-ByName -Root $app.Root -Name $step }
        Save-Shot -Handle $app.Handle -Name $name
    }
    catch {
        Write-Warning "  $name failed: $($_.Exception.Message)"
    }
    finally {
        if ($app) { Stop-Process -Id $app.Process.Id -Force -ErrorAction SilentlyContinue }
    }
}

Write-Host "Done. Screenshots in $OutDir"
