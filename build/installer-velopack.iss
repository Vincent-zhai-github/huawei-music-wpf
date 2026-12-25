; Inno Setup 6 wrapper around Velopack Setup.exe
; Allows choosing a custom installation directory while preserving Velopack delta auto-updates.
; Build command:
;   ISCC.exe /DAppVersion=0.1.12 /DVelopackDir=dist\velopack build\installer-velopack.iss

#ifndef AppVersion
  #define AppVersion "0.1.12"
#endif

#ifndef VelopackDir
  #define VelopackDir "..\dist\velopack"
#endif

[Setup]
AppId={{0B45969C-3C69-4598-9AD0-A1E24F1A71A9}}
AppName=华为音乐
AppVersion={#AppVersion}
AppVerName=华为音乐 {#AppVersion}
AppPublisher=huawei-music-desktop project
DefaultDirName={code:GetDefaultInstallDir}
DisableProgramGroupPage=yes
DirExistsWarning=no
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
UsePreviousAppDir=no
CreateUninstallRegKey=no
Uninstallable=no
OutputDir=..\dist
OutputBaseFilename=HuaweiMusic-win-Setup-{#AppVersion}
SetupIconFile=..\src\HuaweiMusic.Wpf\Assets\app.ico
WizardImageFile=assets\hm_inno_wizard.bmp
WizardSmallImageFile=assets\hm_inno_small.bmp
WizardStyle=modern
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "zhcn"; MessagesFile: "compiler:Default.isl"

[Messages]
SetupWindowTitle=安装 - %1
ButtonBack=< 上一步(&B)
ButtonNext=下一步(&N) >
ButtonInstall=安装(&I)
ButtonFinish=完成(&F)
ButtonCancel=取消
ButtonBrowse=浏览(&R)...
DiskSpaceMBLabel=至少需要 [mb] MB 可用磁盘空间。
DiskSpaceGBLabel=至少需要 [gb] GB 可用磁盘空间。
WelcomeLabel1=欢迎使用 [name] 安装向导
WelcomeLabel2=这将在您的计算机上安装 [name/ver]。%n%n建议在继续之前关闭其他应用程序。
WizardSelectDir=选择安装目录
SelectDirDesc=您想将 [name] 安装到哪里？
SelectDirLabel3=安装程序将把 [name] 安装到以下文件夹。
SelectDirBrowseLabel=要继续，请点击“下一步”。如果要选择其他文件夹，请点击“浏览”。
WizardReady=准备安装
ReadyLabel1=安装程序已准备好在您的计算机上安装 [name]。
ReadyLabel2a=点击“安装”继续，或点击“上一步”更改设置。
ReadyMemoDir=目标目录：
WizardInstalling=正在安装
InstallingLabel=正在安装 [name]，请稍候…
FinishedHeadingLabel=[name] 安装完成
FinishedLabelNoIcons=安装程序已完成 [name] 的安装。
FinishedLabel=安装程序已完成 [name] 的安装。
ClickFinish=点击“完成”退出安装程序。
ExitSetupTitle=退出安装
ExitSetupMessage=安装尚未完成。如果现在退出，程序将不会被安装。%n%n确定要退出安装吗？

[Registry]
Root: HKCU; Subkey: "Software\HuaweiMusicDesktop\Installer"; ValueType: string; ValueName: "InstallDir"; ValueData: "{app}"; Flags: uninsdeletevalue

[Files]
Source: "{#VelopackDir}\HuaweiMusic-win-Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall

[Code]
var
  InstallFailed: Boolean;
  InstallErrorCode: Integer;

function IsProtectedSystemPath(const Dir: string): Boolean;
var
  LowerDir, Pf32, Pf64, WinDir: string;
begin
  LowerDir := Lowercase(AddBackslash(Dir));
  Pf32 := Lowercase(AddBackslash(ExpandConstant('{commonpf32}')));
  Pf64 := Lowercase(AddBackslash(ExpandConstant('{commonpf64}')));
  WinDir := Lowercase(AddBackslash(ExpandConstant('{win}')));
  Result := (Pos(Pf32, LowerDir) = 1) or (Pos(Pf64, LowerDir) = 1) or (Pos(WinDir, LowerDir) = 1);
end;

function CanCreateTempFileIn(const ExistingDir: string): Boolean;
var
  ProbeFile: string;
begin
  ProbeFile := AddBackslash(ExistingDir) + '.hm_write_probe.tmp';
  Result := SaveStringToFile(ProbeFile, 'ok', False);
  if Result then
    DeleteFile(ProbeFile);
end;

function CanWriteInstallTarget(const Dir: string): Boolean;
var
  Target, ParentDir, CheckDir: string;
begin
  Target := RemoveBackslashUnlessRoot(Trim(Dir));
  if Target = '' then
  begin
    Result := False;
    Exit;
  end;

  if DirExists(Target) then
  begin
    if not CanCreateTempFileIn(Target) then
    begin
      Result := False;
      Exit;
    end;
    ParentDir := ExtractFileDir(Target);
    if (ParentDir <> '') and (ParentDir <> Target) and DirExists(ParentDir) then
    begin
      Result := CanCreateTempFileIn(ParentDir);
      Exit;
    end;
    Result := True;
    Exit;
  end;

  CheckDir := ExtractFileDir(Target);
  while (CheckDir <> '') and (not DirExists(CheckDir)) do
  begin
    ParentDir := ExtractFileDir(CheckDir);
    if ParentDir = CheckDir then
      Break;
    CheckDir := ParentDir;
  end;

  if (CheckDir <> '') and DirExists(CheckDir) then
    Result := CanCreateTempFileIn(CheckDir)
  else
    Result := False;
end;

function TryReadRememberedDir(out Dir: string): Boolean;
begin
  Result := False;
  Dir := '';
  if RegQueryStringValue(HKCU, 'Software\HuaweiMusicDesktop\Installer', 'InstallDir', Dir) and (Trim(Dir) <> '') then
  begin
    Dir := Trim(Dir);
    Result := True;
    Exit;
  end;
  if IsWin64 and RegQueryStringValue(HKLM64, 'SOFTWARE\HuaweiMusicDesktop\Installer', 'InstallDir', Dir) and (Trim(Dir) <> '') then
  begin
    Dir := Trim(Dir);
    Result := True;
    Exit;
  end;
  if RegQueryStringValue(HKLM32, 'SOFTWARE\HuaweiMusicDesktop\Installer', 'InstallDir', Dir) and (Trim(Dir) <> '') then
  begin
    Dir := Trim(Dir);
    Result := True;
    Exit;
  end;
end;

function GetDefaultInstallDir(Param: string): string;
var
  PrevDir: string;
begin
  if TryReadRememberedDir(PrevDir) and (not IsProtectedSystemPath(PrevDir)) and CanWriteInstallTarget(PrevDir) then
    Result := RemoveBackslashUnlessRoot(PrevDir)
  else
    Result := ExpandConstant('{localappdata}\HuaweiMusic');
end;

procedure InitializeWizard;
begin
  WizardForm.DirBrowseButton.Caption := '浏览(&R)...';
  InstallFailed := False;
  InstallErrorCode := 0;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    if IsProtectedSystemPath(WizardDirValue) or (not CanWriteInstallTarget(WizardDirValue)) then
    begin
      MsgBox(
        '当前账号对该目录没有完整写入权限（可能是系统保护目录，或该目录由旧版管理员安装包创建），无法完成安装或后续自动更新。' + #13#10 + #13#10 +
        '建议：' + #13#10 +
        '1. 如需安装到原目录，请先在 Windows「应用和功能」中卸载旧版华为音乐；' + #13#10 +
        '2. 或直接改选其他有写入权限的目录（例如默认目录或 E:\HuaweiMusic）。',
        mbError,
        MB_OK
      );
      Result := False;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  SetupExe, Params: string;
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    SetupExe := ExpandConstant('{tmp}\HuaweiMusic-win-Setup.exe');
    Params := '--silent --installto "' + ExpandConstant('{app}') + '"';
    if (not Exec(SetupExe, Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode)) or (ResultCode <> 0) then
    begin
      InstallFailed := True;
      InstallErrorCode := ResultCode;
      MsgBox(
        '华为音乐安装未成功（错误码：' + IntToStr(ResultCode) + '）。' + #13#10 +
        '请先关闭正在运行的华为音乐，或换一个有写入权限的安装目录后重试。' + #13#10 +
        '详细日志：%LocalAppData%\velopack\velopack.log',
        mbError,
        MB_OK
      );
    end;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpFinished) and InstallFailed then
  begin
    WizardForm.FinishedHeadingLabel.Caption := '华为音乐 安装失败';
    WizardForm.FinishedLabel.Caption :=
      '安装过程中出现错误（错误码：' + IntToStr(InstallErrorCode) + '），未能完成安装。' + #13#10 + #13#10 +
      '请先卸载旧版或改选有写入权限的目录后重新运行安装程序。';
  end;
end;
