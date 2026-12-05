; Inno Setup script for dsat
; Build with: ISCC.exe /DSourceDir="..." /DOutDir="..." installer\Setup.iss

#define AppName "dsat"
#define AppVersion "1.2.0"
#define AppPublisher "Wit"
#define AppExeName "dsat.exe"
#define CalibExeName "dsat_adj.exe"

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
AppId={{A1F4A3E9-6F5B-4B90-8F45-6E6A5132F4F5}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\{#AppName}
DisableDirPage=no
UsePreviousAppDir=no
; 不从上次安装记录恢复任务勾选状态，保证「校准台」始终默认不勾选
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

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
; 校准台：可勾选安装，默认不勾选
Name: "calibbench"; Description: "数字对中调节仪校准台 (出厂校验标定工具 dsat_adj)"; Flags: unchecked

[Dirs]
Name: "{app}\IMU_sample\record"
Name: "{app}\camera_captures\record"
Name: "{app}\camera_captures\log"
Name: "{app}\camera_captures\preview_stream"

[Files]
; 主程序与子工具（校准台文件由下方单独控制，默认不安装）
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "dsat_adj.exe,dsat_adj.exe.config,dsat_cal.Engine.exe,dsat_cal.Shared.dll"; Flags: ignoreversion recursesubdirs createallsubdirs
; 校准台程序：仅当勾选 calibbench 任务时安装
Source: "{#SourceDir}\dsat_adj.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: BenchSelected
Source: "{#SourceDir}\dsat_adj.exe.config"; DestDir: "{app}"; Flags: ignoreversion; Check: BenchSelected
Source: "{#SourceDir}\dsat_cal.Engine.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: BenchSelected
Source: "{#SourceDir}\dsat_cal.Shared.dll"; DestDir: "{app}"; Flags: ignoreversion; Check: BenchSelected

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon
Name: "{autoprograms}\数字对中调节仪校准台"; Filename: "{app}\{#CalibExeName}"; Tasks: calibbench

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
var
  // 静默模式下由 /TASKS= 参数决定；交互模式由向导勾选框决定
  UseTasksParam: Boolean;
  BenchRequested: Boolean;

// 校验 .NET Framework 4.6.1 及以上（dsat / dsat_adj 均为 .NET Framework 4.6.1 WinForms）
// NDP\v4\Full 的 Release 值：4.6.1 = 461808，更高版本数值更大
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

// 校准台是否被勾选安装
function BenchSelected(): Boolean;
begin
  if UseTasksParam then
    Result := BenchRequested
  else
    Result := WizardIsTaskSelected('calibbench');
end;

// 静默模式下 Inno Setup 会默认勾选全部任务，导致校准台被意外安装。
// 此处按「未显式指定 /TASKS=calibbench 则不安装校准台」的规则纠正。
function InitializeSetup(): Boolean;
var
  TasksParam: String;
begin
  Result := True;

  if not DotNetInstalled() then
  begin
    MsgBox('本程序需要 .NET Framework 4.6.1 或更高版本。' + #13#10 +
           '请先安装 .NET Framework 4.6.1 后重新运行本安装程序。',
           mbCriticalError, MB_OK);
    Result := False;
    Exit;
  end;

  if WizardSilent then
  begin
    UseTasksParam := True;
    TasksParam := ExpandConstant('{param:Tasks}');
    BenchRequested := (Pos('CALIBBENCH', Uppercase(TasksParam)) > 0);
  end;
end;
