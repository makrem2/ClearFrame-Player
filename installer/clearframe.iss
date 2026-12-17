#define AppName "ClearFrame"
#define AppVersion "0.1.0"
[Setup]
AppPublisher=Makrem Jebali
AppPublisherURL=https://makremjebali.com/
AppSupportURL=https://makremjebali.com/
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={autopf}\ClearFrame
DefaultGroupName=ClearFrame
OutputDir=..\artifacts
OutputBaseFilename=ClearFrame-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
SetupIconFile=..\src\ClearFrame.Desktop\clearframe.ico
UninstallDisplayIcon={app}\ClearFrame.Desktop.exe
ArchitecturesInstallIn64BitMode=x64compatible
LicenseFile=..\LICENSE
[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"
[Files]
Source: "..\artifacts\clearframe-win-x64\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
[Icons]
Name: "{group}\ClearFrame"; Filename: "{app}\ClearFrame.Desktop.exe"
Name: "{autodesktop}\ClearFrame"; Filename: "{app}\ClearFrame.Desktop.exe"; Tasks: desktopicon
[Run]
Filename: "{app}\ClearFrame.Desktop.exe"; Description: "Launch ClearFrame"; Flags: nowait postinstall skipifsilent
