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
AppPublisher=huawei-music-desktop project
DefaultDirName={localappdata}\HuaweiMusic
DisableProgramGroupPage=yes
DirExistsWarning=no
PrivilegesRequired=lowest
UsePreviousAppDir=yes
CreateUninstallRegKey=no
Uninstallable=no
OutputDir=..\dist
OutputBaseFilename=华为音乐-{#AppVersion}-Setup-x64
SetupIconFile=..\src\HuaweiMusic.Wpf\Assets\app.ico
WizardImageFile=assets\hm_dialog.bmp
WizardSmallImageFile=assets\hm_banner.bmp
WizardStyle=modern
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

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
