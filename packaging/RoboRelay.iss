#ifndef AppVersion
  #error AppVersion is required
#endif
[Setup]
AppId={{CB9D3AD2-BA89-4160-989A-16FC6944C2EF}
AppName=RoboRelay
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
AppPublisher=RoboRelay
AppPublisherURL=https://github.com/dameng324/RoboRelay
AppUpdatesURL=https://github.com/dameng324/RoboRelay/releases
DefaultDirName={localappdata}\Programs\RoboRelay
DefaultGroupName=RoboRelay
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
SetupIconFile=..\src\RoboRelay\Assets\RoboRelay.ico
UninstallDisplayIcon={app}\RoboRelay.exe
OutputDir=..\artifacts\release
OutputBaseFilename=RoboRelay-{#AppVersion}-win-x64-setup
AppMutex=Local\RoboRelay.Desktop
CloseApplications=no
[Files]
Source: "..\artifacts\publish\RoboRelay.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\publish\av_libglesv2.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\publish\libHarfBuzzSharp.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\publish\libSkiaSharp.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{group}\RoboRelay"; Filename: "{app}\RoboRelay.exe"
[Run]
Filename: "{app}\RoboRelay.exe"; Description: "Launch RoboRelay"; Flags: postinstall nowait skipifsilent
