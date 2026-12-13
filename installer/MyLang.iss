#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\dist\publish"
#endif

[Setup]
AppId={{8D6B4F7A-9C3E-4B8F-A7D2-5E1B3F9A2C41}
AppName=MyLang
AppVersion={#MyAppVersion}
AppVerName=MyLang {#MyAppVersion}
AppPublisher=ogzhnylcn
AppPublisherURL=https://github.com/ogzhnylcn/MyLang
AppSupportURL=https://github.com/ogzhnylcn/MyLang/issues
AppUpdatesURL=https://github.com/ogzhnylcn/MyLang/releases
DefaultDirName={localappdata}\Programs\MyLang
DefaultGroupName=MyLang
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=MyLang-Setup-{#MyAppVersion}
SetupIconFile=..\MyLang\app.ico
UninstallDisplayIcon={app}\MyLang.exe
UninstallDisplayName=MyLang
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=force
CloseApplicationsFilter=MyLang.exe
RestartApplications=yes

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "Windows açılışında MyLang'ı otomatik başlat"; GroupDescription: "Başlangıç:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\MyLang"; Filename: "{app}\MyLang.exe"; IconFilename: "{app}\MyLang.exe"
Name: "{autodesktop}\MyLang"; Filename: "{app}\MyLang.exe"; IconFilename: "{app}\MyLang.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "MyLang"; ValueData: """{app}\MyLang.exe"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\MyLang.exe"; Description: "MyLang uygulamasını şimdi başlat"; Flags: nowait postinstall skipifsilent
