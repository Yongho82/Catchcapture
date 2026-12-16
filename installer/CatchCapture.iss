#define MyAppName "CatchCapture"
#define MyAppVersion "1.0.6"
#define MyAppPublisher "Ezupsoft"
#define MyAppExeName "CatchCapture.exe"
#define IsBeta "false"

#if DirExists("D:\BuildCache\Catchcapture\publish_folder")
  #define PublishDir "D:\BuildCache\Catchcapture\publish_folder"
#else
  #define PublishDir "..\publish_folder"
#endif

#if DirExists("D:\")
  #define InstallerOutDir "D:\BuildCache\Catchcapture\InstallerOutput"
#else
  #define InstallerOutDir "dist"
#endif

; Inno Setup script for CatchCapture (Self-Contained, Non-Admin User Install)

[Setup]
AppId={{A5A0FAF0-6D1F-4F4E-B2A6-9B8F0F5D2E31}}
#if IsBeta == "true"
  AppName={#MyAppName} Beta
  AppVersion={#MyAppVersion}-beta
  AppVerName={#MyAppName} {#MyAppVersion} Beta
#else
  AppName={#MyAppName}
  AppVersion={#MyAppVersion}
  AppVerName={#MyAppName} {#MyAppVersion}
#endif
AppPublisher={#MyAppPublisher}
; Program Files 대신 사용자 로컬 경로에 설치 (자동 저장/쓰기 권한 문제 및 관리자 권한 UAC 팝업 방지)
DefaultDirName={localappdata}\Programs\{#MyAppName}
PrivilegesRequired=lowest
#if IsBeta == "true"
  DefaultGroupName={#MyAppName} Beta
#else
  DefaultGroupName={#MyAppName}
#endif
DisableDirPage=no
DisableProgramGroupPage=no
#if IsBeta == "true"
  OutputBaseFilename=CatchCapture-Beta-Setup
#else
  OutputBaseFilename=CatchCapture-Setup
#endif
OutputDir={#InstallerOutDir}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=force
; Installer & wizard branding images
SetupIconFile=..\icons\catcha.ico
WizardImageFile=Resources\wizard_banner.bmp
WizardSmallImageFile=Resources\wizard_small.bmp
WizardImageStretch=yes
; Uninstall icon in Control Panel
UninstallDisplayIcon={app}\{#MyAppExeName}

; 언어 감지 및 대화상자 설정
LanguageDetectionMethod=uilanguage
ShowLanguageDialog=yes

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "schinese"; MessagesFile: "Languages\ChineseSimplified.isl"
Name: "tchinese"; MessagesFile: "Languages\ChineseTraditional.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "italian"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "portuguese"; MessagesFile: "compiler:Languages\Portuguese.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "indonesian"; MessagesFile: "Languages\Indonesian.isl"
Name: "thai"; MessagesFile: "Languages\Thai.isl"
Name: "vietnamese"; MessagesFile: "Languages\Vietnamese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startmenu"; Description: "{cm:CreateQuickLaunchIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Self-contained dotnet publish output (includes .NET 8 runtime & icons)
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

; FFmpeg (동영상 녹화/변환용)
Source: "Resources\ffmpeg.exe"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
; Start Menu shortcuts - 각 언어별 적절한 이름
#if IsBeta == "true"
  Name: "{group}\캐치캡처 Beta"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: korean; Tasks: startmenu
  Name: "{group}\{#MyAppName} Beta"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: english; Tasks: startmenu
  Name: "{group}\キャッチキャプチャ Beta"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: japanese; Tasks: startmenu
  Name: "{group}\捕捉截图 Beta"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: schinese; Tasks: startmenu
#else
  Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Tasks: startmenu
  Name: "{group}\キャッチキャプチャ"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: japanese; Tasks: startmenu
  Name: "{group}\捕捉截图"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: schinese; Tasks: startmenu
  Name: "{group}\捕捉截圖"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: tchinese; Tasks: startmenu
  Name: "{group}\캐치캡처"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: korean; Tasks: startmenu
#endif

; Desktop shortcuts - 각 언어별 적절한 이름
#if IsBeta == "true"
  Name: "{userdesktop}\캐치캡처 Beta"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: korean; Tasks: desktopicon
  Name: "{userdesktop}\{#MyAppName} Beta"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: english; Tasks: desktopicon
  Name: "{userdesktop}\キャッチキャプチャ Beta"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: japanese; Tasks: desktopicon
  Name: "{userdesktop}\捕捉截图 Beta"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: schinese; Tasks: desktopicon
#else
  Name: "{userdesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Tasks: desktopicon
  Name: "{userdesktop}\キャッチキャプチャ"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: japanese; Tasks: desktopicon
  Name: "{userdesktop}\捕捉截图"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: schinese; Tasks: desktopicon
  Name: "{userdesktop}\捕捉截圖"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: tchinese; Tasks: desktopicon
  Name: "{userdesktop}\캐치캡처"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\icons\catcha.ico"; Languages: korean; Tasks: desktopicon
#endif

[Run]
; Self-contained 배포이므로 별도 .NET 런타임 설치 없이 설치 완료 후 바로 실행
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
// 구버전(1.0.1 등 기존 경로) 업그레이드 시 이전 설치만 정리하고 사용자 데이터({localappdata}\CatchCapture)는 보존
function GetUninstallString(): String;
var
  sUnInstPath: String;
  sUnInstPathKey: String;
begin
  sUnInstPath := '';
  sUnInstPathKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{A5A0FAF0-6D1F-4F4E-B2A6-9B8F0F5D2E31}}_is1';
  
  if RegQueryStringValue(HKCU, sUnInstPathKey, 'UninstallString', sUnInstPath) then
    Result := sUnInstPath
  else if RegQueryStringValue(HKLM, sUnInstPathKey, 'UninstallString', sUnInstPath) then
    Result := sUnInstPath
  else
    Result := '';
end;

function InitializeSetup(): Boolean;
var
  sUnInstallString: String;
  iResultCode: Integer;
begin
  Result := True;
  sUnInstallString := GetUninstallString();
  
  if sUnInstallString <> '' then
  begin
    sUnInstallString := RemoveQuotes(sUnInstallString);
    Exec(sUnInstallString, '/SILENT /NORESTART /SUPPRESSMSGBOXES', '', SW_HIDE, ewWaitUntilTerminated, iResultCode);
  end;
end;

[UninstallDelete]
Type: filesandordirs; Name: "{app}\*"
