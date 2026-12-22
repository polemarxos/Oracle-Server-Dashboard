; Inno Setup for Oracle Server Dashboard.
; At the start it asks: install only for me (no administrator, in %LOCALAPPDATA%\Programs, the default)
; or for all users (administrator, in Program Files). Command line: /CURRENTUSER or /ALLUSERS.
; The app updates itself by replacing its files in this folder (it downloads the portable release file
; by its exact name, never the Setup), so in an all-users install the folder is made writable for users.
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\app"
#endif

[Setup]
AppId={{91A871FD-746E-5EDA-AF7C-C7E02B3DF592}
AppName=Oracle Server Dashboard
AppVersion={#AppVersion}
AppVerName=Oracle Server Dashboard {#AppVersion}
AppPublisher=polemarxos
AppPublisherURL=https://polemarxos.github.io/app/oracle-server-dashboard/
AppSupportURL=https://github.com/polemarxos/Oracle-Server-Dashboard/issues
DefaultDirName={autopf}\Oracle Server Dashboard
DefaultGroupName=Oracle Server Dashboard
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
UsePreviousPrivileges=yes
OutputDir=..\dist
OutputBaseFilename=OracleServerDashboard-Setup-{#AppVersion}
SetupIconFile=..\OracleServerDashboard\app.ico
UninstallDisplayIcon={app}\OracleServerDashboard.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no

[Languages]
#if FileExists(CompilerPath + "Languages\Unofficial\Greek.isl")
Name: "greek"; MessagesFile: "compiler:Languages\Unofficial\Greek.isl"
#elif FileExists(CompilerPath + "Languages\Greek.isl")
Name: "greek"; MessagesFile: "compiler:Languages\Greek.isl"
#endif
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Dirs]
; Self-update writes here, also in an all-users install.
Name: "{app}"; Permissions: users-modify

[Files]
Source: "{#SourceDir}\OracleServerDashboard.exe"; DestDir: "{app}"; Flags: ignoreversion

[UninstallDelete]
; Files the app made itself (update leftovers, downloaded tools, settings, logs)
Type: files; Name: "{app}\OracleServerDashboard*.old*"
Type: files; Name: "{app}\*.old.exe"
Type: filesandordirs; Name: "{app}\tools"

[Icons]
Name: "{group}\Oracle Server Dashboard"; Filename: "{app}\OracleServerDashboard.exe"
Name: "{group}\{cm:UninstallProgram,Oracle Server Dashboard}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Oracle Server Dashboard"; Filename: "{app}\OracleServerDashboard.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\OracleServerDashboard.exe"; Description: "{cm:LaunchProgram,Oracle Server Dashboard}"; Flags: nowait postinstall skipifsilent shellexec

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usUninstall) and not UninstallSilent then
    if MsgBox('Να σβηστούν και τα δεδομένα σου (addons);' + #13#10 +
              'Delete your data too (addons)?' + #13#10#13#10 +
              'Όχι / No = μένουν στον φάκελο για επόμενη εγκατάσταση. They stay for a later install.',
              mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      DelTree(ExpandConstant('{app}\addons'), True, True, True);
    end;
end;
