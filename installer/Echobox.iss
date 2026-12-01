; Installeur Windows d'Echobox (Inno Setup 6), compilé par le workflow de release :
;   iscc /DAppVersion=X.Y.Z /DSourceDir=<dossier publish> /DOutputDir=<sortie> installer\Echobox.iss
; Produit Echobox-Setup.exe. Installation pour l'utilisateur courant, sans droits administrateur,
; dans %LOCALAPPDATA%\Programs\Echobox : le même dossier que la mise à jour automatique.
; L'installeur installe aussi .NET 8 Desktop et VB-Cable s'ils manquent (scripts PowerShell
; partagés avec install.bat), puis propose de redémarrer si VB-Cable vient d'être installé.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{6F3C1E2A-8B4D-4E7F-9A15-EC0B0C5E8A11}
AppName=Echobox
AppVersion={#AppVersion}
AppVerName=Echobox {#AppVersion}
AppPublisher=0xAt0m
AppPublisherURL=https://github.com/0xAt0m/Echobox
AppSupportURL=https://github.com/0xAt0m/Echobox/issues
AppUpdatesURL=https://github.com/0xAt0m/Echobox/releases
DefaultDirName={localappdata}\Programs\Echobox
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=Echobox-Setup
SetupIconFile=..\src\app.ico
UninstallDisplayIcon={app}\Echobox.exe
UninstallDisplayName=Echobox
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no
VersionInfoVersion={#AppVersion}
VersionInfoProductName=Echobox

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "desktopicon"; Description: "Créer un raccourci sur le Bureau"; GroupDescription: "Raccourcis :"

[Files]
Source: "{#SourceDir}\Echobox.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\rnnoise.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\install-dotnet.ps1"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "..\install-vbcable.ps1"; DestDir: "{tmp}"; Flags: deleteafterinstall

[Icons]
Name: "{userprograms}\Echobox"; Filename: "{app}\Echobox.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\Echobox"; Filename: "{app}\Echobox.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Echobox.exe"; Description: "Lancer Echobox"; Flags: nowait postinstall skipifsilent; Check: not NeedRestart

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/IM Echobox.exe /F"; Flags: runhidden; RunOnceId: "StopEchobox"

[UninstallDelete]
; Fichiers ajoutés par la mise à jour automatique (anciennes versions, scripts). Les sons et
; réglages (%APPDATA%\Echobox) ne sont jamais supprimés.
Type: filesandordirs; Name: "{app}"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "Echobox"; Flags: uninsdeletevalue dontcreatekey; ValueType: none

[Code]
var
  RebootNeeded: Boolean;

function SetEnvironmentVariable(lpName, lpValue: String): Boolean;
  external 'SetEnvironmentVariableW@kernel32.dll stdcall';

function RunScript(const Script, Args: String): Integer;
var
  Code: Integer;
begin
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
              '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{tmp}\' + Script) + '" ' + Args,
              '', SW_SHOW, ewWaitUntilTerminated, Code) then
    Code := 1;
  Result := Code;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  // Echobox reste dans la zone de notification : on la ferme avant de remplacer ses fichiers.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM Echobox.exe /F', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM Soundboard.exe /F', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if CurStep <> ssPostInstall then Exit;

  WizardForm.StatusLabel.Caption := 'Installation de .NET 8 (si nécessaire)...';
  Code := RunScript('install-dotnet.ps1', '');
  // .NET installé dans le profil (sans droits administrateur) : Echobox, lancée à la fin de
  // l'installation, doit le trouver tout de suite (la variable utilisateur ne vaut qu'aux prochains lancements).
  if (Code = 0) and not FileExists(ExpandConstant('{commonpf64}\dotnet\dotnet.exe')) and
     FileExists(ExpandConstant('{localappdata}\Microsoft\dotnet\dotnet.exe')) then
    SetEnvironmentVariable('DOTNET_ROOT', ExpandConstant('{localappdata}\Microsoft\dotnet'));
  if Code <> 0 then
    SuppressibleMsgBox('.NET 8 Desktop n''a pas pu être installé automatiquement. Echobox ne démarrera pas sans lui.' + #13#10#13#10 +
      'Installe « .NET Desktop Runtime 8 » (Windows x64) depuis https://dotnet.microsoft.com/download/dotnet/8.0, puis lance Echobox.',
      mbError, MB_OK, IDOK);

  WizardForm.StatusLabel.Caption := 'Installation de VB-Cable (si nécessaire)...';
  Code := RunScript('install-vbcable.ps1', '');
  if Code = 2 then
    RebootNeeded := True
  else if Code <> 0 then
    SuppressibleMsgBox('VB-Cable n''a pas pu être installé automatiquement. Echobox fonctionnera sans micro virtuel.' + #13#10#13#10 +
      'Installe-le depuis https://vb-audio.com/Cable/ (VBCABLE_Setup_x64.exe en administrateur), puis redémarre.',
      mbInformation, MB_OK, IDOK);
end;

// Inno Setup propose alors « Redémarrer maintenant » ou « Redémarrer plus tard » sur la dernière page.
function NeedRestart(): Boolean;
begin
  Result := RebootNeeded;
end;
