; Shiori Patches installer. Built on CI with:
;   iscc /DArch=x64 /DVersion=0.2.0 /DSource=out\x64 installer\ShioriPatches.iss
; Installs for the current user into %LOCALAPPDATA%\Programs\Shiori Patches (no admin prompt),
; adds a Start menu shortcut and an uninstaller. Patch data in %LOCALAPPDATA%\Shiori Patches stays.

#ifndef Arch
  #define Arch "x64"
#endif
#ifndef Version
  #define Version "0.0.0"
#endif
#ifndef Source
  #define Source "..\out\" + Arch
#endif

[Setup]
AppId={{CD08ABDA-14DF-493C-ADDE-2DB07BE24B78}
AppName=Shiori Patches
AppVersion={#Version}
AppVerName=Shiori Patches {#Version}
AppPublisher=OWCramer
AppPublisherURL=https://github.com/OWCramer/shiori-patches-windows
AppSupportURL=https://github.com/OWCramer/shiori-patches-windows/issues
AppUpdatesURL=https://github.com/OWCramer/shiori-patches-windows/releases
DefaultDirName={autopf}\Shiori Patches
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\dist
OutputBaseFilename=ShioriPatches-Setup-{#Arch}
SetupIconFile=..\src\ShioriPatches.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\Shiori Patches.exe
UninstallDisplayName=Shiori Patches
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
VersionInfoVersion={#Version}

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Shiori Patches"; Filename: "{app}\Shiori Patches.exe"
Name: "{autodesktop}\Shiori Patches"; Filename: "{app}\Shiori Patches.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Shiori Patches.exe"; Description: "{cm:LaunchProgram,Shiori Patches}"; Flags: nowait postinstall skipifsilent
; The app's updater runs setup with /SILENT /update=1, and gets reopened when it's done.
Filename: "{app}\Shiori Patches.exe"; Flags: nowait; Check: IsUpdate

[Code]
function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:update|0}') = '1';
end;
