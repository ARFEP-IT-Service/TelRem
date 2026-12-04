<#
.SYNOPSIS
    Erstellt das Windows-Setup: artifacts/TelRem-Setup-<Version>.exe

.DESCRIPTION
    Baut den Client (build/publish.ps1) und packt ihn mit Inno Setup 6 zu einer Setup-Datei.
    Das Setup installiert ohne Administratorrechte für den angemeldeten Benutzer, legt einen Startmenü-Eintrag an
    und richtet auf Wunsch den Start mit Windows ein. Spätere Versionen aktualisieren die vorhandene Installation.

    Voraussetzung: Inno Setup 6  (winget install JRSoftware.InnoSetup)
#>
param([switch]$SkipPublish)

$ErrorActionPreference = "Stop"
$Root = (Resolve-Path "$PSScriptRoot\..").Path

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 nicht gefunden. Installieren mit:  winget install JRSoftware.InnoSetup" }

if (-not $SkipPublish) { & (Join-Path $PSScriptRoot "publish.ps1") -SkipController }

$source = Join-Path $Root "artifacts\TelRem"
if (-not (Test-Path (Join-Path $source "TelRem.Client.exe"))) { throw "Client-Paket fehlt: $source" }
if (-not (Test-Path (Join-Path $source "pjsua2.dll"))) { Write-Warning "pjsua2.dll fehlt – dieses Setup enthält nur die Simulation." }

$version = ([xml](Get-Content (Join-Path $Root "Directory.Build.props"))).Project.PropertyGroup.Version
Write-Host "`n==> Setup $version" -ForegroundColor Cyan
& $iscc /Qp "/DAppVersion=$version" "/DSourceDir=$source" "/DOutputDir=$(Join-Path $Root 'artifacts')" (Join-Path $PSScriptRoot "installer\TelRem.iss")
if ($LASTEXITCODE) { throw "Inno Setup ist fehlgeschlagen." }

$setup = Join-Path $Root "artifacts\TelRem-Setup-$version.exe"
Write-Host ("    {0}  ({1:N1} MB)" -f $setup, ((Get-Item $setup).Length / 1MB))
