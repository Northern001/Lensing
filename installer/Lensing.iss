; Lensing per-user installer (Inno Setup 7).
; Build: py installer/make_art.py; py scripts/build_installer.py
; Manual: iscc /DAppVersion=1.1.36 /DAppVersion4=1.1.36.0 installer\Lensing.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef AppVersion4
  #define AppVersion4 "0.0.0.0"
#endif

#define AppName "Lensing"
#define AppPublisher "Northern001"
#define AppURL "https://github.com/Northern001/Lensing"
#define AppExe "lensing-gui.exe"

[Setup]
AppId={{6E1B6D3A-6C7B-4A0E-9D3E-6B0F2E4A7C11}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
AppUpdatesURL={#AppURL}/releases
DefaultDirName={localappdata}\Programs\Lensing
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=Lensing-{#AppVersion}-setup
SetupIconFile=..\src\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
WizardImageFile=art\wizard.bmp
WizardImageStretch=yes
WizardSmallImageFile=art\wizard-small.bmp
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
VersionInfoVersion={#AppVersion4}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} desktop download manager
VersionInfoCopyright=MIT License
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
CloseApplications=no
RestartApplications=no
AllowNoIcons=yes
SetupLogging=yes

[Languages]
Name: "chinesesimp"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "桌面快捷方式"; GroupDescription: "创建快捷方式"; Flags: unchecked
Name: "startmenuicon"; Description: "开始菜单快捷方式"; GroupDescription: "创建快捷方式"; Flags: checkedonce

[InstallDelete]
; Clean up the previous NSIS uninstaller and its Start Menu folder so the
; Programs list does not keep a broken entry after switching to Inno Setup.
Type: files; Name: "{app}\uninstall.exe"
Type: filesandordirs; Name: "{autoprograms}\Lensing"

[Files]
Source: "..\lensing.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\app-{#AppVersion}\lensing-gui.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\CHANGELOG.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\start-server.bat"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\portable-quickstart.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\extractors\ytdlp.py"; DestDir: "{app}\extractors"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: startmenuicon
Name: "{autoprograms}\卸载 {#AppName}"; Filename: "{uninstallexe}"; Tasks: startmenuicon
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "运行 {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\com.lensing.host.json"
Type: files; Name: "{app}\com.turboget.host.json"
Type: files; Name: "{app}\app.log"
Type: files; Name: "{app}\gui.log"

[Code]
function FindWindowW(lpClassName, lpWindowName: String): Integer;
  external 'FindWindowW@user32.dll stdcall';

function IsLensingRunning: Boolean;
begin
  Result := (FindWindowW('', 'Lensing 下载管理器') <> 0) or
            (FindWindowW('LensingMainWnd', '') <> 0) or
            (FindWindowW('TurboGetMainWnd', '') <> 0);
end;

function InitializeSetup: Boolean;
begin
  Result := True;
  if IsLensingRunning then
  begin
    if not WizardSilent then
      MsgBox('Lensing 正在运行。请先从托盘右键退出，再继续安装。',
             mbError, MB_OK);
    Result := False;
  end;
end;

procedure InitializeWizard;
var
  PreviousDir: String;
begin
  { Honour a custom install path chosen in the old NSIS installer. }
  if RegQueryStringValue(HKCU, 'Software\Lensing', 'InstallDir', PreviousDir) and
     (PreviousDir <> '') then
    WizardForm.DirEdit.Text := PreviousDir;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  OldDir: String;
begin
  if CurStep = ssInstall then
  begin
    { Migrating from the old NSIS installer: its desktop shortcut should
      follow the current task choice, so drop it before [Icons] runs. }
    if RegKeyExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\Lensing') then
      DeleteFile(ExpandConstant('{autodesktop}\Lensing.lnk'));
    { Remove the legacy NSIS uninstall entry and app key; Inno Setup writes
      its own uninstall data under a different key. }
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\Lensing');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Lensing');
  end;

  if CurStep = ssPostInstall then
  begin
    { One-time migration from a 1.0.0 TurboGet per-user install. }
    OldDir := ExpandConstant('{localappdata}\Programs\TurboGet');
    if (not FileExists(ExpandConstant('{app}\Lensing.ini'))) and
       FileExists(OldDir + '\TurboGet.ini') then
      CopyFile(OldDir + '\TurboGet.ini', ExpandConstant('{app}\Lensing.ini'), False);
    if (not FileExists(ExpandConstant('{app}\Lensing.tasks'))) and
       FileExists(OldDir + '\TurboGet.tasks') then
      CopyFile(OldDir + '\TurboGet.tasks', ExpandConstant('{app}\Lensing.tasks'), False);
  end;
end;

function InitializeUninstall: Boolean;
begin
  Result := True;
  if IsLensingRunning then
  begin
    if not UninstallSilent then
      MsgBox('Lensing 正在运行。请先从托盘右键退出，再卸载。', mbError, MB_OK);
    Result := False;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  AppDir: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    AppDir := ExpandConstant('{app}');

    { Native messaging registration always points at the program files. }
    DeleteFile(AppDir + '\com.lensing.host.json');
    DeleteFile(AppDir + '\com.turboget.host.json');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Microsoft\Edge\NativeMessagingHosts\com.lensing.host');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Microsoft\Edge\NativeMessagingHosts\com.turboget.host');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Google\Chrome\NativeMessagingHosts\com.lensing.host');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Google\Chrome\NativeMessagingHosts\com.turboget.host');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Lensing');

    { Keep user data by default in silent uninstall; ask interactively. }
    if (not UninstallSilent) and
       (MsgBox('是否同时删除 Lensing 的设置、任务列表和日志？' + #13#10 +
               '选择“否”会保留它们，方便以后重装。',
               mbConfirmation, MB_YESNO) = IDYES) then
    begin
      DeleteFile(AppDir + '\Lensing.ini');
      DeleteFile(AppDir + '\Lensing.tasks');
      DeleteFile(AppDir + '\Lensing.tasks.json');
      DeleteFile(AppDir + '\app.log');
      DeleteFile(AppDir + '\gui.log');
    end;
  end;
end;
