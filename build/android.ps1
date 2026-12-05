<#
.SYNOPSIS
    Baut die Android-App: artifacts/TelRem-<Version>-android.apk

.DESCRIPTION
    Voraussetzungen:
      - .NET SDK mit der Workload "android"  (dotnet workload install android)
      - Android-SDK (Plattform 36, Build-Tools) und ein JDK 17 oder 21
      - build/pjsip/build-pjsip.ps1 (erzeugt die C#-Bindings) und build/pjsip/build-pjsip-android.ps1 (libpjsua2.so)

    Ohne -Keystore entsteht eine mit dem Debug-Schlüssel signierte APK – zum Ausprobieren, nicht zum Verteilen.
    Zum Verteilen: -Keystore <Datei> -KeyAlias <Alias> und das Passwort in der Umgebungsvariable TELREM_KEYSTORE_PASSWORD.

.PARAMETER Dotnet
    Pfad zu dotnet.exe, falls die Workload in einer eigenen SDK-Kopie liegt (sonst TELREM_DOTNET oder "dotnet" aus dem PATH).
#>
param(
    [string]$Configuration = "Release",
    [string]$Dotnet = $env:TELREM_DOTNET,
    [string]$Keystore,
    [string]$KeyAlias = "telrem",
    [switch]$NoPackage
)

$ErrorActionPreference = "Stop"
$Root = (Resolve-Path "$PSScriptRoot\..").Path
$Out  = Join-Path $Root "artifacts"

if (-not $Dotnet) {
    $local = Join-Path $env:LOCALAPPDATA "Programs\dotnet-telrem\dotnet.exe"
    $Dotnet = if (Test-Path $local) { $local } else { "dotnet" }
}
if ($Dotnet -ne "dotnet") { $env:DOTNET_ROOT = Split-Path $Dotnet }

$sdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, "$env:LOCALAPPDATA\Android\Sdk") | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $sdk) { throw "Android-SDK nicht gefunden (ANDROID_HOME setzen)." }
$jdk = $env:JAVA_HOME
if (-not $jdk) {
    $java = Get-Command java -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
    if ($java) { $jdk = Split-Path (Split-Path $java) }
}
if (-not $jdk) { throw "JDK nicht gefunden (JAVA_HOME setzen)." }

$version = ([xml](Get-Content (Join-Path $Root "Directory.Build.props"))).Project.PropertyGroup.Version
$project = Join-Path $Root "src\TelRem.Android\TelRem.Android.csproj"
# Versionscode: 1.2.3 -> 10203 (muss mit jeder Veröffentlichung steigen)
$parts = $version.Split('.') | ForEach-Object { [int]$_ }
$code = $parts[0] * 10000 + $parts[1] * 100 + $parts[2]

$props = @(
    "-p:AndroidSdkDirectory=$sdk", "-p:JavaSdkDirectory=$jdk", "-p:ApplicationVersion=$code",
    # Keine Debug-Daten und keine Pfade dieses Rechners in den Programmdateien
    "-p:PathMap=$Root=/_/"
)
if ($Configuration -eq "Release") { $props += "-p:DebugType=none", "-p:DebugSymbols=false" }
if ($Keystore) {
    if (-not $env:TELREM_KEYSTORE_PASSWORD) { throw "TELREM_KEYSTORE_PASSWORD ist nicht gesetzt." }
    $props += "-p:AndroidKeyStore=true", "-p:AndroidSigningKeyStore=$Keystore", "-p:AndroidSigningKeyAlias=$KeyAlias",
              "-p:AndroidSigningKeyPass=env:TELREM_KEYSTORE_PASSWORD", "-p:AndroidSigningStorePass=env:TELREM_KEYSTORE_PASSWORD"
}

foreach ($abi in "arm64-v8a", "x86_64") {
    if (-not (Test-Path (Join-Path $Root "native\out\android\$abi\libpjsua2.so"))) {
        Write-Warning "libpjsua2.so ($abi) fehlt – auf solchen Geräten kann die App nur simulieren. Erst build/pjsip/build-pjsip-android.ps1 ausführen."
    }
}

# Fertige Pakete eines früheren Laufs entfernen: sonst signiert der Build nicht neu, wenn sich nur der Schlüssel ändert
Get-ChildItem (Join-Path $Root "src\TelRem.Androidin\$Configuration"), (Join-Path $Root "src\TelRem.Android\obj\$Configuration") `
    -Recurse -Include *.apk, *.aab -ErrorAction SilentlyContinue | Remove-Item -Force

Write-Host "`n==> TelRem für Android $version ($Configuration)" -ForegroundColor Cyan
$target = if ($NoPackage) { "build" } else { "publish" }
& $Dotnet $target $project -c $Configuration --nologo -v quiet @props | Out-Host
if ($LASTEXITCODE) { throw "Build fehlgeschlagen." }
if ($NoPackage) { return }

$apk = Get-ChildItem (Join-Path $Root "src\TelRem.Android\bin\$Configuration") -Recurse -Filter "*-Signed.apk" |
       Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $apk) { throw "APK nicht gefunden." }
New-Item -ItemType Directory -Force $Out | Out-Null
$name = if ($Keystore) { "TelRem-$version-android.apk" } else { "TelRem-$version-android-debugkey.apk" }
Copy-Item $apk.FullName (Join-Path $Out $name) -Force
Write-Host ("    {0}  ({1:N1} MB)" -f (Join-Path $Out $name), ((Get-Item (Join-Path $Out $name)).Length / 1MB))
