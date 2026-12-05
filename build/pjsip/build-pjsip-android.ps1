<#
.SYNOPSIS
    Baut PJSIP (pjsua2) für Android und legt libpjsua2.so je Architektur nach native/out/android/<abi>.

.DESCRIPTION
    Nutzt den CMake-Build von pjproject mit dem Android-NDK. Die C#-Bindings sind dieselben wie unter Windows
    (src/TelRem.Client.Core/Sip/Pjsua2/Generated, erzeugt von build-pjsip.ps1) – hier entsteht nur die native Bibliothek.

    Voraussetzungen: Android-SDK mit NDK, CMake >= 3.28 und Ninja (z. B. aus den Visual Studio Build Tools),
    SWIG (wird von build-pjsip.ps1 nach native/tools/swig geladen), Git.
#>
param(
    [string]$PjVersion = "2.18",
    [string[]]$Abis = @("arm64-v8a", "x86_64"),
    [int]$ApiLevel = 26,
    [switch]$Clean
)

$ErrorActionPreference = "Stop"
$Root    = (Resolve-Path "$PSScriptRoot\..\..").Path
$Native  = Join-Path $Root "native"
$PjDir   = Join-Path $Native "pjproject-android"
$Namespace = "TelRem.Client.Sip.Pjsua2"

function Step($msg) { Write-Host "`n==> $msg" -ForegroundColor Cyan }

# ---------------------------------------------------------------- Werkzeuge
$sdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, "$env:LOCALAPPDATA\Android\Sdk") | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $sdk) { throw "Android-SDK nicht gefunden (ANDROID_HOME setzen)." }
$ndk = Get-ChildItem (Join-Path $sdk "ndk") -Directory | Sort-Object Name | Select-Object -Last 1 -ExpandProperty FullName
if (-not $ndk) { throw "Android-NDK nicht gefunden (sdkmanager `"ndk;<Version>`")." }

$cmake = Get-Command cmake -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
$ninja = Get-Command ninja -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $cmake -or -not $ninja) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $vsPath  = & $vswhere -latest -products * -property installationPath
    $vsCMake = Join-Path $vsPath "Common7\IDE\CommonExtensions\Microsoft\CMake"
    if (-not $cmake) { $cmake = Join-Path $vsCMake "CMake\bin\cmake.exe" }
    if (-not $ninja) { $ninja = Join-Path $vsCMake "Ninja\ninja.exe" }
}
if (-not (Test-Path $cmake) -or -not (Test-Path $ninja)) { throw "CMake und Ninja nicht gefunden." }

$swig = Get-Command swig -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $swig) {
    $swig = Get-ChildItem (Join-Path $Native "tools\swig") -Recurse -Filter swig.exe -ErrorAction SilentlyContinue |
            Select-Object -First 1 -ExpandProperty FullName
}
if (-not $swig) { throw "SWIG nicht gefunden – zuerst build-pjsip.ps1 ausführen." }
Write-Host "NDK: $ndk`nCMake: $cmake`nSWIG: $swig"

# ---------------------------------------------------------------- pjproject
if (-not (Test-Path $PjDir)) {
    Step "Klone pjproject $PjVersion"
    git clone --depth 1 --branch $PjVersion https://github.com/pjsip/pjproject.git $PjDir
    if ($LASTEXITCODE) { throw "git clone fehlgeschlagen" }
}
Copy-Item (Join-Path $PSScriptRoot "config_site_android.h") (Join-Path $PjDir "pjlib\include\pj\config_site.h") -Force

# ---------------------------------------------------------------- je Architektur
$src = $PjDir -replace '\\', '/'
foreach ($abi in $Abis) {
    Step "Baue libpjsua2.so ($abi, API $ApiLevel)"
    $build = Join-Path $Native "out\android-build\$abi"
    if ($Clean) { Remove-Item $build -Recurse -Force -ErrorAction SilentlyContinue }

    # -ffile-prefix-map: keine Pfade dieses Rechners in der Bibliothek
    $flags = "-ffile-prefix-map=$src=pjproject"
    & $cmake -G Ninja -S $PjDir -B $build `
        "-DCMAKE_MAKE_PROGRAM=$ninja" `
        "-DCMAKE_TOOLCHAIN_FILE=$ndk\build\cmake\android.toolchain.cmake" `
        "-DANDROID_ABI=$abi" "-DANDROID_PLATFORM=android-$ApiLevel" "-DANDROID_STL=c++_static" `
        "-DCMAKE_BUILD_TYPE=Release" "-DBUILD_SHARED_LIBS=OFF" `
        "-DCMAKE_C_FLAGS=$flags" "-DCMAKE_CXX_FLAGS=$flags" `
        "-DPJ_BUILD_SWIG_CSHARP=ON" "-DPJSUA2_CSHARP_NAMESPACE=$Namespace" "-DPJSUA2_MAUI_DIR=" "-DSWIG_EXECUTABLE=$swig" `
        "-DPJMEDIA_WITH_VIDEO=OFF" "-DPJLIB_WITH_SSL=none" "-DPJMEDIA_WITH_OPUS_CODEC=OFF" `
        "-DPJ_BUILD_APPS=OFF" "-DBUILD_TESTING=OFF"
    if ($LASTEXITCODE) { throw "CMake-Konfiguration fehlgeschlagen ($abi)" }

    & $cmake --build $build --target pjsua2_csharp
    if ($LASTEXITCODE) { throw "Build fehlgeschlagen ($abi)" }

    $lib = Get-ChildItem $build -Recurse -Filter libpjsua2.so | Select-Object -First 1
    if (-not $lib) { throw "libpjsua2.so nicht gefunden ($abi)" }
    $out = Join-Path $Native "out\android\$abi"
    New-Item -ItemType Directory -Force $out | Out-Null
    # Symbole entfernen: kleiner, und ohne Debug-Angaben
    & (Join-Path $ndk "toolchains\llvm\prebuilt\windows-x86_64\bin\llvm-strip.exe") --strip-unneeded -o (Join-Path $out "libpjsua2.so") $lib.FullName
    Write-Host ("  {0}  ({1:N1} MB)" -f (Join-Path $out "libpjsua2.so"), ((Get-Item (Join-Path $out "libpjsua2.so")).Length / 1MB))
}

Step "Fertig"
