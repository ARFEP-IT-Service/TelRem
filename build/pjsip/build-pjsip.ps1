<#
.SYNOPSIS
    Baut PJSIP (pjsua2) für Windows x64 und erzeugt die C#-Bindings für TelRem.Client.

.DESCRIPTION
    1. Klont pjproject (falls nicht vorhanden) nach native/pjproject
    2. Kopiert config_site.h
    3. Lädt SWIG (portable) nach native/tools, falls nicht im PATH
    4. Baut die statischen PJSIP-Bibliotheken (Release-Static, /MT) per MSBuild
    5. Erzeugt C#-Wrapper (src/TelRem.Client.Core/Sip/Pjsua2/Generated) und pjsua2_wrap.cpp per SWIG
    6. Kompiliert native/out/win-x64/pjsua2.dll

    Voraussetzungen: Visual Studio (Build Tools) mit C++-Workload, Git.
#>
param(
    [string]$PjVersion = "2.18",
    [string]$Platform = "x64",
    [switch]$Clean
)

$ErrorActionPreference = "Stop"
$Root      = (Resolve-Path "$PSScriptRoot\..\..").Path
$Native    = Join-Path $Root "native"
$PjDir     = Join-Path $Native "pjproject"
$OutDir    = Join-Path $Native "out\win-$Platform"
$WrapDir   = Join-Path $Native "out\swig"
$CsOutDir  = Join-Path $Root "src\TelRem.Client.Core\Sip\Pjsua2\Generated"
$Namespace = "TelRem.Client.Sip.Pjsua2"

function Step($msg) { Write-Host "`n==> $msg" -ForegroundColor Cyan }

# ---------------------------------------------------------------- Visual Studio
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vsPath  = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vsPath) { throw "Visual Studio mit C++-Workload nicht gefunden." }
$msbuild = Join-Path $vsPath "MSBuild\Current\Bin\amd64\MSBuild.exe"
$vcvars  = Join-Path $vsPath "VC\Auxiliary\Build\vcvars64.bat"
$toolset = Resolve-Path (Join-Path $vsPath "MSBuild\Microsoft\VC\*\Platforms\x64\PlatformToolsets") |
           ForEach-Object { Get-ChildItem -LiteralPath $_.Path -Directory } |
           Where-Object Name -match '^v\d+$' | Sort-Object Name | Select-Object -Last 1 -ExpandProperty Name
if (-not $toolset) { throw "Kein C++-PlatformToolset gefunden." }
Write-Host "Visual Studio: $vsPath (Toolset $toolset)"

# ---------------------------------------------------------------- pjproject
if (-not (Test-Path $PjDir)) {
    Step "Klone pjproject $PjVersion"
    git clone --depth 1 --branch $PjVersion https://github.com/pjsip/pjproject.git $PjDir
    if ($LASTEXITCODE) { throw "git clone fehlgeschlagen" }
}
Copy-Item (Join-Path $PSScriptRoot "config_site.h") (Join-Path $PjDir "pjlib\include\pj\config_site.h") -Force

# ---------------------------------------------------------------- SWIG
$swig = Get-Command swig -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $swig) {
    $swig = Get-ChildItem (Join-Path $Native "tools\swig") -Recurse -Filter swig.exe -ErrorAction SilentlyContinue |
            Select-Object -First 1 -ExpandProperty FullName
}
if (-not $swig) {
    Step "Lade SWIG"
    $dl = Join-Path $Native "tools\dl"; New-Item -ItemType Directory -Force $dl | Out-Null
    $zip = Join-Path $dl "swigwin.zip"
    Invoke-WebRequest "https://sourceforge.net/projects/swig/files/swigwin/swigwin-4.3.1/swigwin-4.3.1.zip/download" -OutFile $zip -UserAgent "curl"
    Expand-Archive $zip (Join-Path $Native "tools\swig") -Force
    $swig = Get-ChildItem (Join-Path $Native "tools\swig") -Recurse -Filter swig.exe | Select-Object -First 1 -ExpandProperty FullName
}
Write-Host "SWIG: $swig"

# Der Compiler soll keine Pfade dieses Rechners in die DLL schreiben (__FILE__ in Meldungen von PJSIP):
# alles bis einschließlich native\ wird abgeschnitten. Gilt für MSBuild und den cl-Aufruf weiter unten.
$env:CL = "/d1trimfile:$Native\"

# ---------------------------------------------------------------- PJSIP-Bibliotheken
Step "Baue PJSIP-Bibliotheken (Release-Static|$Platform)"
$target = if ($Clean) { "libpjproject:Rebuild;pjsua2_lib:Rebuild" } else { "libpjproject;pjsua2_lib" }
& $msbuild (Join-Path $PjDir "pjproject-vs14.sln") /t:$target /m /nologo /v:minimal `
    /p:Configuration=Release-Static /p:Platform=$Platform /p:PlatformToolset=$toolset
if ($LASTEXITCODE) { throw "MSBuild fehlgeschlagen" }

# ---------------------------------------------------------------- SWIG-Wrapper
Step "Erzeuge C#-Bindings"
Remove-Item $CsOutDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $CsOutDir, $WrapDir, $OutDir | Out-Null
$includes = "pjlib", "pjlib-util", "pjmedia", "pjsip", "pjnath" | ForEach-Object { "-I$PjDir\$_\include" }
& $swig -c++ -csharp -w312 -namespace $Namespace -dllimport pjsua2 @includes `
    -outdir $CsOutDir -o (Join-Path $WrapDir "pjsua2_wrap.cpp") (Join-Path $PjDir "pjsip-apps\src\swig\pjsua2.i")
if ($LASTEXITCODE) { throw "SWIG fehlgeschlagen" }

# ---------------------------------------------------------------- pjsua2.dll
Step "Kompiliere pjsua2.dll"
$libs = @(
    Get-ChildItem (Join-Path $PjDir "lib") -Filter "libpjproject-*-$Platform-*-Release-Static.lib"
    Get-ChildItem (Join-Path $PjDir "pjsip\lib") -Filter "pjsua2-lib-*-$Platform-*-Release-Static.lib"
) | ForEach-Object { "`"$($_.FullName)`"" }
if ($libs.Count -lt 2) { throw "PJSIP-Bibliotheken nicht gefunden." }

$incFlags = "pjlib", "pjlib-util", "pjmedia", "pjsip", "pjnath" | ForEach-Object { "/I`"$PjDir\$_\include`"" }
$sysLibs  = "Iphlpapi.lib dsound.lib dxguid.lib netapi32.lib mswsock.lib ws2_32.lib ole32.lib user32.lib gdi32.lib advapi32.lib winmm.lib secur32.lib crypt32.lib bcrypt.lib shlwapi.lib"
$cmd = "`"$vcvars`" >nul && cl /nologo /LD /MT /O2 /EHsc /W1 /DNDEBUG /DWIN64 /DPJ_WIN64=1 /DPJ_M_X86_64=1 " +
       "$($incFlags -join ' ') `"$WrapDir\pjsua2_wrap.cpp`" /Fo`"$WrapDir\\`" /Fe`"$OutDir\pjsua2.dll`" " +
       "/link $($libs -join ' ') $sysLibs"
cmd /c $cmd
if ($LASTEXITCODE) { throw "Kompilieren von pjsua2.dll fehlgeschlagen" }

Step "Fertig"
Write-Host "  Native DLL : $OutDir\pjsua2.dll"
Write-Host "  C#-Wrapper : $CsOutDir ($((Get-ChildItem $CsOutDir -Filter *.cs).Count) Dateien)"
