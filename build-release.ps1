#requires -version 5.1
<#
.SYNOPSIS
    Tests, publishes, and Authenticode-signs BMTB_FiveM_DLSS5_Installer.exe.

.DESCRIPTION
    Prepares the embedded payload, runs the safety tests, then publishes a
    self-contained win-x64 single-file FiveM EXE to dist\ and signs it.

    Signing uses (in order):
      1. -Thumbprint / $env:BMTB_SIGN_THUMBPRINT
      2. -PfxPath / $env:BMTB_SIGN_PFX (password $env:BMTB_SIGN_PFX_PASSWORD)
      3. An existing CurrentUser code-signing certificate whose subject contains BMTB
      4. A CurrentUser self-signed CN=BMTB code-signing certificate created once

    A purchased Authenticode certificate (thumbprint or PFX) should replace the
    self-signed cert for public SmartScreen trust.
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$SkipPayload,
    [switch]$SkipSign,
    [string]$Thumbprint = $env:BMTB_SIGN_THUMBPRINT,
    [string]$PfxPath = $env:BMTB_SIGN_PFX,
    [string]$PfxPassword = $env:BMTB_SIGN_PFX_PASSWORD,
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

$project = Join-Path $PSScriptRoot 'BMTB.FiveMDLSSInstaller\BMTB.FiveMDLSSInstaller.csproj'
$solution = Join-Path $PSScriptRoot 'BMTB.FiveMDLSSInstaller.sln'
$dist = Join-Path $PSScriptRoot 'dist'
$exeName = 'BMTB_FiveM_DLSS5_Installer.exe'

function Get-SignToolPath {
    $pf86 = [Environment]::GetFolderPath('ProgramFilesX86')
    $kitRoot = Join-Path $pf86 'Windows Kits\10\bin'
    if (Test-Path -LiteralPath $kitRoot) {
        $found = Get-ChildItem -LiteralPath $kitRoot -Recurse -Filter 'signtool.exe' -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($found) {
            return $found.FullName
        }
    }

    $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }

    return $null
}

function Get-OrCreateBmtbCodeSigningCert {
    param(
        [string]$RequestedThumbprint,
        [string]$RequestedPfx,
        [string]$RequestedPassword
    )

    if (-not [string]::IsNullOrWhiteSpace($RequestedThumbprint)) {
        $match = Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\My -ErrorAction SilentlyContinue |
            Where-Object { $_.Thumbprint -eq $RequestedThumbprint -and $_.HasPrivateKey } |
            Select-Object -First 1
        if (-not $match) {
            throw "Code-signing certificate thumbprint $RequestedThumbprint was not found in CurrentUser or LocalMachine My."
        }
        return $match
    }

    if (-not [string]::IsNullOrWhiteSpace($RequestedPfx)) {
        if (-not (Test-Path -LiteralPath $RequestedPfx)) {
            throw "PFX not found: $RequestedPfx"
        }

        $secure = if ([string]::IsNullOrWhiteSpace($RequestedPassword)) {
            New-Object System.Security.SecureString
        } else {
            ConvertTo-SecureString $RequestedPassword -AsPlainText -Force
        }

        return New-Object System.Security.Cryptography.X509Certificates.X509Certificate2(
            (Resolve-Path -LiteralPath $RequestedPfx).Path,
            $secure,
            [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet
        )
    }

    $existing = Get-ChildItem Cert:\CurrentUser\My -ErrorAction SilentlyContinue |
        Where-Object {
            $_.HasPrivateKey -and
            $_.Subject -match 'CN=BMTB(\b|,|$)' -and
            $_.NotAfter -gt (Get-Date) -and
            @($_.EnhancedKeyUsageList | ForEach-Object { $_.FriendlyName }) -contains 'Code Signing'
        } |
        Sort-Object NotAfter -Descending |
        Select-Object -First 1

    if ($existing) {
        return $existing
    }

    Write-Host 'No BMTB code-signing certificate found. Creating a CurrentUser self-signed cert...' -ForegroundColor Yellow
    $created = New-SelfSignedCertificate `
        -Type CodeSigningCert `
        -Subject 'CN=BMTB' `
        -FriendlyName 'BMTB Code Signing' `
        -CertStoreLocation 'Cert:\CurrentUser\My' `
        -KeyExportPolicy NonExportable `
        -NotAfter (Get-Date).AddYears(3)

    if (-not $created) {
        throw 'Could not create a BMTB code-signing certificate. Install a purchased Authenticode PFX or pass -Thumbprint.'
    }

    Write-Host "Created self-signed cert $($created.Thumbprint). Replace this with a purchased Authenticode certificate for public trust." -ForegroundColor Yellow
    return $created
}

function Sign-PublishedExe {
    param(
        [Parameter(Mandatory)][string]$ExePath,
        [Parameter(Mandatory)]$Certificate,
        [string]$Timestamp
    )

    $signTool = Get-SignToolPath
    if ($signTool) {
        Write-Host "Signing with signtool ($signTool)..." -ForegroundColor Cyan
        & $signTool sign /fd SHA256 /td SHA256 /tr $Timestamp /sha1 $Certificate.Thumbprint $ExePath
        if ($LASTEXITCODE -ne 0) {
            throw "signtool failed with exit code $LASTEXITCODE"
        }
        return
    }

    Write-Host 'signtool not found; signing with Set-AuthenticodeSignature...' -ForegroundColor Cyan
    $result = Set-AuthenticodeSignature -FilePath $ExePath -Certificate $Certificate -HashAlgorithm SHA256 -TimestampServer $Timestamp
    if ($result.Status -ne 'Valid' -and $result.Status -ne 'UnknownError') {
        # UnknownError can occur when the timestamp server is slow; still require a signature blob.
        if ($result.Status -ne 'Valid') {
            Write-Host "Signature status: $($result.Status) $($result.StatusMessage)" -ForegroundColor Yellow
        }
    }

    $verify = Get-AuthenticodeSignature -FilePath $ExePath
    if ($verify.SignerCertificate -eq $null) {
        throw "Authenticode signature was not written to $ExePath. Status=$($verify.Status) $($verify.StatusMessage)"
    }
}

if (-not $SkipPayload) {
    Write-Host 'Preparing payload...' -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'tools\prepare-payload.ps1')
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
        throw "prepare-payload.ps1 failed with exit code $LASTEXITCODE"
    }
}

if (-not $SkipTests) {
    Write-Host 'Running tests...' -ForegroundColor Cyan
    dotnet test $solution -c Release --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Tests failed with exit code $LASTEXITCODE"
    }
}

if (Test-Path -LiteralPath $dist) {
    Remove-Item -LiteralPath $dist -Recurse -Force
}

New-Item -ItemType Directory -Path $dist -Force | Out-Null

Write-Host 'Publishing self-contained win-x64 FiveM EXE...' -ForegroundColor Cyan

dotnet publish $project `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=false `
    -p:PublishTrimmed=false `
    -o $dist

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$published = Join-Path $dist $exeName
if (-not (Test-Path -LiteralPath $published)) {
    throw "Publish succeeded but $exeName was not found in dist\"
}

if (-not $SkipSign) {
    $cert = Get-OrCreateBmtbCodeSigningCert -RequestedThumbprint $Thumbprint -RequestedPfx $PfxPath -RequestedPassword $PfxPassword
    Sign-PublishedExe -ExePath $published -Certificate $cert -Timestamp $TimestampUrl
    $signature = Get-AuthenticodeSignature -LiteralPath $published
    Write-Host "Signed: $($signature.Status)  $($signature.SignerCertificate.Subject)" -ForegroundColor Green
}

$sizeMb = [math]::Round((Get-Item -LiteralPath $published).Length / 1MB, 1)
Write-Host ''
Write-Host "Published: $published" -ForegroundColor Green
Write-Host "Size: $sizeMb MB"
Write-Host 'Done.'
