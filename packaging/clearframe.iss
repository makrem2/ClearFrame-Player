; Inno Setup installer script (Windows only; not built in the Linux VM).
; Code signing certificate is an open founder decision (audit C-12).
#define MyAppName "ClearFrame"
#define MyAppVersion "0.1.0"
[Setup]
AppPublisher=Makrem Jebali
AppPublisherURL=https://makremjebali.com/
AppSupportURL=https://makremjebali.com/
AppName={#MyAppName}
AppVersion={#MyAppVersion}
DefaultDirName={autopf}\ClearFrame
OutputBaseFilename=ClearFrame-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
LicenseFile=..\LICENSE
[Files]
Source: "..\artifacts\clearframe-win-x64\*"; DestDir: "{app}"; Flags: recursesubdirs
[Icons]
Name: "{autoprograms}\ClearFrame"; Filename: "{app}\ClearFrame.Desktop.exe"
