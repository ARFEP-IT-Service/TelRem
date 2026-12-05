; TelRem – Setup für Windows (Inno Setup 6). Wird von build/installer.ps1 mit /DAppVersion=… /DSourceDir=… aufgerufen.
; Installiert ohne Administratorrechte für den angemeldeten Benutzer.
; Hinweis: Diese Datei muss als UTF-8 mit BOM gespeichert sein, sonst werden Umlaute im Setup falsch angezeigt.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\artifacts\TelRem"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\artifacts"
#endif

#define AppName "TelRem"
#define AppExe "TelRem.Client.exe"

[Setup]
; Feste Kennung: daran erkennt Windows spätere Versionen als Update derselben App
AppId={{6C0B1C39-6C5B-4F0B-9D7C-7E1A0D3B5A21}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=TelRem
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=TelRem-Setup-{#AppVersion}
SetupIconFile=..\..\src\TelRem.Client.Core\Assets\telrem.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Läuft TelRem aus diesem Ordner noch (auch nur im Infobereich), wird es für das Update beendet
CloseApplications=force
RestartApplications=no

[Languages]
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "autostart"; Description: "Mit Windows starten (im Hintergrund, damit Anrufe ankommen)"; GroupDescription: "Start:"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Derselbe Eintrag, den der Schalter "Mit Windows starten" in der App setzt
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "TelRem"; ValueData: """{app}\{#AppExe}"" --background"; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; Update aus der App heraus (stilles Setup mit /UPDATE=show oder /UPDATE=background): TelRem danach wieder starten
Filename: "{app}\{#AppExe}"; Parameters: "{code:UpdateStartArgs}"; Flags: nowait; Check: IsAppUpdate

[Code]
function IsAppUpdate: Boolean;
begin
  Result := ExpandConstant('{param:UPDATE|}') <> '';
end;

function UpdateStartArgs(Param: String): String;
begin
  if ExpandConstant('{param:UPDATE|}') = 'background' then Result := '--background' else Result := '';
end;

// Laufende App beenden, damit sich ihre Dateien entfernen lassen – nur die aus diesem Installationsordner,
// nicht etwa eine zweite Kopie an anderer Stelle.
procedure StopInstalledApp;
var
  ResultCode: Integer;
  Exe, Command: String;
begin
  Exe := ExpandConstant('{app}\{#AppExe}');
  Command := '-NoProfile -Command "Get-Process TelRem.Client -ErrorAction SilentlyContinue | ' +
             'Where-Object { $_.Path -eq ''' + Exe + ''' } | Stop-Process -Force"';
  Exec('powershell.exe', Command, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

// Einstellungen, Kontakte und Verlauf liegen in %APPDATA%\TelRem und bleiben beim Deinstallieren erhalten –
// außer der Benutzer möchte sie ausdrücklich mit entfernen.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    StopInstalledApp;

  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
    if MsgBox('Sollen auch die Einstellungen, Kontakte und der Anrufverlauf von TelRem gelöscht werden?',
              mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      DelTree(ExpandConstant('{userappdata}\TelRem'), True, True, True);
      DelTree(ExpandConstant('{localappdata}\TelRem'), True, True, True);
    end;
end;
