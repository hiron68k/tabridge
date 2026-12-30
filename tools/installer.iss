; Tabridge のインストーラー（Inno Setup）。tools/release.ps1 から呼ぶ。
; 定義: AppVersion（版）, SourceDir（publish の出力）, OutDir, Arch（x64 | arm64）
; 既定は全ユーザー向け（Program Files\Tabridge。管理者権限が必要）。最初の画面で「自分だけ」を選ぶと管理者権限なしで
; %LOCALAPPDATA%\Programs\Tabridge に入る。署名は無いので初回は SmartScreen の警告が出る。

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif

[Setup]
AppId={{5BAF7580-CC13-4117-97CA-25E603BC0029}
AppName=Tabridge
AppVersion={#AppVersion}
AppPublisher=hironsoft
DefaultDirName={autopf}\Tabridge
DefaultGroupName=Tabridge
UninstallDisplayIcon={app}\Tabridge.exe
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#OutDir}
OutputBaseFilename=Tabridge-{#AppVersion}-{#Arch}-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
CloseApplications=yes
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif

[Languages]
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"

[Tasks]
Name: "desktopicon"; Description: "デスクトップにショートカットを作る"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Tabridge"; Filename: "{app}\Tabridge.exe"
Name: "{autodesktop}\Tabridge"; Filename: "{app}\Tabridge.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Tabridge.exe"; Description: "Tabridge を起動する"; Flags: nowait postinstall skipifsilent
