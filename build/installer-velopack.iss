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

[Run]
Filename: "{tmp}\HuaweiMusic-win-Setup.exe"; Parameters: "--silent --installto ""{app}"""; StatusMsg: "正在安装华为音乐…"; Flags: waituntilterminated

[Code]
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
  if RegQueryStringValue(HKLM64, 'SOFTWARE\HuaweiMusicDesktop\Installer', 'InstallDir', Dir) and (Trim(Dir) <> '') then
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
  if TryReadRememberedDir(PrevDir) and (not IsProtectedSystemPath(PrevDir)) then
    Result := RemoveBackslashUnlessRoot(PrevDir)
  else
    Result := ExpandConstant('{localappdata}\HuaweiMusic');
end;

procedure InitializeWizard;
begin
  WizardForm.DirBrowseButton.Caption := '浏览(&R)...';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    if IsProtectedSystemPath(WizardDirValue) then
    begin
      MsgBox(
        '所选目录位于受系统保护的 Program Files / Windows 目录下，普通权限无法写入，会导致后续自动更新失败。' + #13#10 +
        '建议选择其他目录（例如默认目录或 D:\HuaweiMusic）。',
        mbError,
        MB_OK
      );
      Result := False;
    end;
  end;
end;
