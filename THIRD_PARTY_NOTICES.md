# Third-party notices

The TelRem source code in this repository is licensed under the [MIT License](LICENSE).
It uses the third-party components listed below, each under its own license.

## Important: PJSIP and built client binaries

The softphone (`src/TelRem.Client.Core`, with the heads `src/TelRem.Client` for Windows and
`src/TelRem.Android`) uses **PJSIP** for SIP and audio. PJSIP is **not** part of this
repository: `build/pjsip/build-pjsip.ps1` downloads and builds it, and the generated bindings and
`pjsua2.dll` are not committed.

PJSIP is licensed under the **GNU General Public License, version 2 or later** (a commercial license
is available from its authors). The MIT license of the TelRem source code is compatible with the GPL,
but a **built client that contains PJSIP is a combined work**. If you distribute such a build
(the ZIP package, the setup or the APK created by `build/publish.ps1`, `build/installer.ps1` or `build/android.ps1`), you must do so
under the terms of the GPL: pass on the GPL license text and make the complete corresponding source
code available – this repository plus the PJSIP sources of the version used
(see `build/pjsip/build-pjsip.ps1`, currently pjproject 2.18).

Without PJSIP the client builds with a simulation engine only and contains no GPL code.
The controller (`src/TelRem.Controller`), the relay (`src/TelRem.Relay`) and the shared contracts
(`src/TelRem.Shared`) do not use PJSIP.

| Component | Used by | License |
|---|---|---|
| [PJSIP / pjproject](https://github.com/pjsip/pjproject) | Client (built separately) | GPL-2.0-or-later, or commercial |
| Components bundled with pjproject (libsrtp, Speex, GSM, iLBC, G.722.1, libresample, WebRTC AEC, …) | Client (inside `pjsua2.dll`) | see `third_party/` in pjproject |

## Client

| Component | License |
|---|---|
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) (incl. Fluent theme) | MIT |
| [Inter](https://github.com/rsms/inter) font (via Avalonia.Fonts.Inter) | SIL Open Font License 1.1 |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MIT |
| [Material Icons](https://github.com/google/material-design-icons) (icon outlines in `App.axaml`) | Apache-2.0 |
| [.NET runtime and libraries](https://github.com/dotnet/runtime) (bundled in self-contained packages) | MIT |
| [SkiaSharp](https://github.com/mono/SkiaSharp) and [Skia](https://skia.org/) (rendering, via Avalonia) | MIT / BSD-3-Clause |
| [HarfBuzzSharp](https://github.com/mono/SkiaSharp) and [HarfBuzz](https://github.com/harfbuzz/harfbuzz) (text shaping, via Avalonia) | MIT |

### Android app only

| Component | License |
|---|---|
| [.NET for Android](https://github.com/dotnet/android) (runtime, bindings) | MIT |
| [AndroidX libraries](https://developer.android.com/jetpack/androidx) (via Avalonia.Android) | Apache-2.0 |

## Controller and relay

| Component | License |
|---|---|
| [ASP.NET Core](https://github.com/dotnet/aspnetcore) | MIT |
| [Entity Framework Core](https://github.com/dotnet/efcore) | MIT |
| [Npgsql](https://github.com/npgsql/npgsql) and Npgsql.EntityFrameworkCore.PostgreSQL | PostgreSQL License |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | MIT |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) | Apache-2.0 |
| [SQLite](https://www.sqlite.org/) | Public domain |
| [Microsoft.IdentityModel](https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet) (JWT) | MIT |

## Build tools (not redistributed as part of TelRem)

| Tool | Purpose | License |
|---|---|---|
| [SWIG](https://www.swig.org/) | generates the C# bindings for PJSIP | GPL-3.0 (generated code is not covered) |
| [Inno Setup](https://jrsoftware.org/isinfo.php) | creates the Windows setup | Inno Setup License |

## Deployment examples

The files in `deploy/` reference container images that are pulled at run time and are not part of
this repository: PostgreSQL (PostgreSQL License), coturn (BSD-3-Clause), Caddy (Apache-2.0),
Asterisk (GPL-2.0).
