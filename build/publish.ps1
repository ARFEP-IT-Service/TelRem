<#
.SYNOPSIS
    Erstellt verteilbare Pakete: den Client als ZIP (läuft ohne installiertes .NET) und den Controller.

.DESCRIPTION
    artifacts/TelRem-<Version>-win-x64.zip          Softphone inkl. pjsua2.dll – entpacken und TelRem.Client.exe starten
    artifacts/TelRem-Controller-<Version>-win-x64.zip  Controller (Windows); für Linux/Docker siehe deploy/
    artifacts/TelRem-Relay-<Version>-portable.zip      Relay für Windows/Linux (benötigt die ASP.NET-Core-Laufzeit)

    Vorher einmal build/pjsip/build-pjsip.ps1 ausführen, sonst enthält der Client nur die Simulation.
#>
param([switch]$SkipController)

$ErrorActionPreference = "Stop"
$Root = (Resolve-Path "$PSScriptRoot\..").Path
$Out  = Join-Path $Root "artifacts"

function Publish($project, $name, [switch]$Portable) {
    $version = ([xml](Get-Content (Join-Path $Root "Directory.Build.props"))).Project.PropertyGroup.Version
    $dir = Join-Path $Out $name
    $suffix = if ($Portable) { "portable" } else { "win-x64" }
    $zip = Join-Path $Out "$name-$version-$suffix.zip"

    Write-Host "`n==> $name $version" -ForegroundColor Cyan
    Remove-Item $dir, $zip -Recurse -Force -ErrorAction SilentlyContinue
    # Keine Debug-Daten und keine Pfade dieses Rechners in den Programmdateien
    $neutral = @("-p:DebugType=none", "-p:DebugSymbols=false", "-p:PathMap=$Root=/_/")
    if ($Portable) { dotnet publish $project -c Release -o $dir --nologo -v quiet @neutral | Out-Host }
    else { dotnet publish $project -c Release -r win-x64 --self-contained true -o $dir --nologo -v quiet @neutral | Out-Host }
    if ($LASTEXITCODE) { throw "dotnet publish fehlgeschlagen: $name" }
    Get-ChildItem $dir -Filter *.pdb -Recurse | Remove-Item
    Copy-Item (Join-Path $Root "LICENSE"), (Join-Path $Root "THIRD_PARTY_NOTICES.md") $dir
    # Ein Client mit PJSIP wird unter der GPL weitergegeben -> deren Text gehört ins Paket
    $gpl = Join-Path $Root "native\pjproject\COPYING"
    if ((Test-Path (Join-Path $dir "pjsua2.dll")) -and (Test-Path $gpl)) { Copy-Item $gpl (Join-Path $dir "LICENSE-PJSIP-GPL.txt") }
    Compress-Archive -Path "$dir\*" -DestinationPath $zip
    Write-Host ("    {0}  ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
    return $dir
}

$client = Publish (Join-Path $Root "src\TelRem.Client\TelRem.Client.csproj") "TelRem"
if (-not (Test-Path (Join-Path $client "pjsua2.dll"))) {
    Write-Warning "pjsua2.dll fehlt – dieses Paket kann nur simulieren. Erst build/pjsip/build-pjsip.ps1 ausführen."
}
if (-not $SkipController) {
    Publish (Join-Path $Root "src\TelRem.Controller\TelRem.Controller.csproj") "TelRem-Controller" | Out-Null
    # Relay: läuft meist auf einem Linux-Server -> betriebssystemunabhängig, Start mit "dotnet TelRem.Relay.dll"
    Publish (Join-Path $Root "src\TelRem.Relay\TelRem.Relay.csproj") "TelRem-Relay" -Portable | Out-Null
}
