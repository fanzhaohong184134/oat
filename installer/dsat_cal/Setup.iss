; Inno Setup script for dsat_cal
; Build with: ISCC.exe /DSourceDir="..." /DOutDir="..." dsat_cal\Setup.iss

#define AppName "dsat_cal"
#define AppVersion "1.0.0"
#define AppPublisher "Wit"
#define AppExeName "dsat_cal.UI.exe"
#define EngineExeName "dsat_cal.Engine.exe"

#ifndef SourceDir
  #error SourceDir is not defined. Pass /DSourceDir="absolute staging path"
#endif

#ifndef OutDir
  #define OutDir "."
#endif

; 构建时传入 /DCommitHash=xxx，安装包文件名追加 commit 短号，便于区分部署版本
#ifndef CommitHash
  #define CommitHash ""
#endif
#if CommitHash != ""
  #define SetupSuffix "_" + CommitHash
#else
  #define SetupSuffix ""
#endif

[Setup]
AppId={{B2E4F6A8-7C9D-4E0F-1A3B-5C7D9E0F1A2B}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\{#AppName}
DisableDirPage=no
UsePreviousAppDir=no
UsePreviousTasks=no
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir={#OutDir}
OutputBaseFilename={#AppName}_Setup_{#AppVersion}{#SetupSuffix}
Compression=lzma
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
UninstallDisplayIcon={app}\{#AppExeName}
; 应用未退出时文件被锁 → 卸载/安装前强制关闭，避免残留与"文件占用"失败
CloseApplications=force
CloseApplicationsFilter=*.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Dirs]
Name: "{app}\device_info"
Name: "{app}\device_info\AT1"
Name: "{app}\device_info\AT1\camera_calibration\input"
Name: "{app}\device_info\AT1\camera_calibration\output"
Name: "{app}\device_info\AT1\mounting_calibration\input"
Name: "{app}\device_info\AT1\mounting_calibration\output"
Name: "{app}\device_info\AT1\heading_calibration\input"
Name: "{app}\device_info\AT1\heading_calibration\output"
Name: "{app}\device_info\AT1\factory_verification\input"
Name: "{app}\device_info\AT1\factory_verification\output"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
function DotNetInstalled(): Boolean;
var
  Release: Cardinal;
begin
  Result := False;
  if RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) then
    Result := Release >= 461808
  else if RegQueryDWordValue(HKLM, 'SOFTWARE\Wow6432Node\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) then
    Result := Release >= 461808;
end;

// 安装/卸载前强制结束仍在运行的应用与引擎子进程
// (UI 关闭后引擎子进程可能残留并锁住安装目录文件，导致卸载失败)
procedure TerminateApp();
var
  ResultCode: Integer;
begin
  Exec('taskkill', '/F /IM ' + '{#AppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec('taskkill', '/F /IM ' + '{#EngineExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(500);
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  TerminateApp();
  if not DotNetInstalled() then
  begin
    MsgBox('本程序需要 .NET Framework 4.6.1 或更高版本。' + #13#10 +
           '请先安装 .NET Framework 4.6.1 后重新运行本安装程序。',
           mbCriticalError, MB_OK);
    Result := False;
  end;
end;

function InitializeUninstall(): Boolean;
begin
  TerminateApp();
  Result := True;
end;
