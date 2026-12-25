#ifndef MyAppVersion
  #define MyAppVersion "2.1.2"
#endif
#ifndef MyArch
  #define MyArch "x64"
#endif
#ifndef SourceDir
  #define SourceDir "..\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64"
#endif
#define PurgeAppId "{8E6C34A2-7F19-4C8B-A540-9D31E20B1045}"

[Setup]
AppId={{#PurgeAppId}
AppName=Purge
AppVersion={#MyAppVersion}
AppVerName=Purge {#MyAppVersion} ({#MyArch})
AppPublisher=Steven Koulo
AppPublisherURL=https://github.com/stvekoulo/purge
AppSupportURL=https://github.com/halerose/qingli
AppUpdatesURL=https://github.com/halerose/qingli/releases
DefaultDirName={autopf}\Purge
DefaultGroupName=Purge
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\dist
OutputBaseFilename=Purge-{#MyAppVersion}-win-{#MyArch}-Setup
SetupIconFile=..\Assets\AppIcon.ico
UninstallDisplayIcon={app}\Purge.exe
UninstallDisplayName=Purge
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
AppMutex=Local\PurgeWin_SingleInstance_Mutex,PurgeWin_SingleInstance_Mutex
CloseApplications=yes
RestartApplications=no
#if MyArch == "x64"
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#elif MyArch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "chinesesimplified"; MessagesFile: "Languages\ChineseSimplified.isl"

[CustomMessages]
english.UpdateWaitFailed=Purge could not be closed safely. Close Purge and run the installer again.
french.UpdateWaitFailed=Purge n'a pas pu se fermer en toute sécurité. Fermez Purge puis relancez le programme d'installation.
chinesesimplified.UpdateWaitFailed=无法安全等待 Purge 退出。请关闭 Purge，然后重新运行安装程序。
english.RepairPurge=Repair Purge
french.RepairPurge=Réparer Purge
chinesesimplified.RepairPurge=修复 Purge

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; AfterInstall: RecordInstalledFile

[Icons]
Name: "{autoprograms}\Purge"; Filename: "{app}\Purge.exe"; IconFilename: "{app}\Assets\AppIcon.ico"
Name: "{autoprograms}\{cm:RepairPurge}"; Filename: "{app}\Purge.exe"; Parameters: "--recover"; IconFilename: "{app}\Assets\AppIcon.ico"
Name: "{autodesktop}\Purge"; Filename: "{app}\Purge.exe"; IconFilename: "{app}\Assets\AppIcon.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\Purge.exe"; Description: "{cm:LaunchProgram,Purge}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\Purge.exe"; Flags: nowait runasoriginaluser; Check: IsPurgeUpdate

[UninstallRun]
Filename: "{app}\Purge.exe"; Parameters: "--uninstall-cleanup"; Flags: runhidden; RunOnceId: "CleanupPurgeTasks"

#include "UpdateHandoff.iss"
#include "IconCache.iss"
#include "UpgradeFiles.iss"
