; Lensing per-user installer (Inno Setup 7).
; Build: py installer/make_art.py; py scripts/build_installer.py
; Manual: iscc /DAppVersion=1.1.36 /DAppVersion4=1.1.36.0 installer\Lensing.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef AppVersion4
  #define AppVersion4 "0.0.0.0"
#endif

; Version inside ext\Lensing.crx. The browsers refuse an external extension whose
; registered version differs from its manifest, and the CRX is only re-signed
; when the extension itself changes.
#ifndef ExtVersion
  #define ExtVersion AppVersion
#endif

; Lite build (P1-7): framework-dependent exe, passed from scripts/build_installer.py --lite
#ifndef AppPublishDir
  #define AppPublishDir "app-" + AppVersion
#endif
#ifndef CliSource
  #define CliSource "..\lensing.exe"
#endif
#ifndef OutputBase
  #define OutputBase "Lensing-" + AppVersion + "-setup"
#endif
#ifndef LiteBuild
  #define LiteBuild "0"
#endif

#define AppName "Lensing"
#define AppPublisher "Northern001"
#define AppURL "https://github.com/Northern001/Lensing"
#define AppExe "lensing-gui.exe"
; Self-hosted extension ID (derived from browser-extension/manifest.json "key").
#define ExtId "nccabneokjklhpbchcnmfofhhngipjhp"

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
OutputBaseFilename={#OutputBase}
SetupIconFile=..\app\Lensing.App\app.ico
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
; browserext must not be "checkedonce": that flag unticks a previously selected
; task on every upgrade, and an unticked browserext removes the registration.
Name: "desktopicon"; Description: "桌面快捷方式"; GroupDescription: "创建快捷方式"; Flags: unchecked
Name: "startmenuicon"; Description: "开始菜单快捷方式"; GroupDescription: "创建快捷方式"; Flags: checkedonce
Name: "browserext"; Description: "为 Microsoft Edge / Google Chrome 安装 Lensing 下载接管扩展"; GroupDescription: "浏览器集成"

[InstallDelete]
; Clean up the previous NSIS uninstaller and its Start Menu folder so the
; Programs list does not keep a broken entry after switching to Inno Setup.
Type: files; Name: "{app}\uninstall.exe"
Type: filesandordirs; Name: "{autoprograms}\Lensing"

[Files]
Source: "{#CliSource}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\{#AppPublishDir}\lensing-gui.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\CHANGELOG.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\start-server.bat"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\portable-quickstart.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\extractors\ytdlp.py"; DestDir: "{app}\extractors"; Flags: ignoreversion
Source: "ext\Lensing.crx"; DestDir: "{app}\extension"; Flags: ignoreversion; Tasks: browserext
Source: "..\browser-extension\*"; DestDir: "{app}\extension\unpacked"; Excludes: "README.md"; Flags: ignoreversion recursesubdirs createallsubdirs; Tasks: browserext

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: startmenuicon
Name: "{autoprograms}\卸载 {#AppName}"; Filename: "{uninstallexe}"; Tasks: startmenuicon
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{code:GetEdgeExe}"; Parameters: "edge://extensions/?id={#ExtId}"; Description: "重启后打开 Edge 扩展页启用 Lensing 扩展"; Flags: nowait postinstall skipifsilent; Tasks: browserext; Check: HasEdgeExe
Filename: "{code:GetChromeExe}"; Parameters: "chrome://extensions/?id={#ExtId}"; Description: "重启后打开 Chrome 扩展页启用 Lensing 扩展"; Flags: nowait postinstall skipifsilent unchecked; Tasks: browserext; Check: HasChromeExe
Filename: "{app}\{#AppExe}"; Description: "运行 {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\com.lensing.host.json"
Type: files; Name: "{app}\com.turboget.host.json"
Type: files; Name: "{app}\app.log"
Type: files; Name: "{app}\app.log.1"
Type: files; Name: "{app}\gui.log"
Type: files; Name: "{app}\Lensing.log.jsonl"
Type: files; Name: "{app}\Lensing.log.jsonl.1"
Type: files; Name: "{app}\Lensing.db"
Type: files; Name: "{app}\Lensing.db-wal"
Type: files; Name: "{app}\Lensing.db-shm"

[Code]
function FindWindowW(lpClassName, lpWindowName: String): Integer;
  external 'FindWindowW@user32.dll stdcall';
function OpenMutexW(dwDesiredAccess: Cardinal; bInheritHandle: Boolean; lpName: String): THandle;
  external 'OpenMutexW@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function EdgeExePath: String;
var
  P: String;
begin
  Result := '';
  if RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe', '', P) and FileExists(P) then
    Result := P
  else if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe', '', P) and FileExists(P) then
    Result := P
  else if FileExists(ExpandConstant('{pf32}\Microsoft\Edge\Application\msedge.exe')) then
    Result := ExpandConstant('{pf32}\Microsoft\Edge\Application\msedge.exe')
  else if FileExists(ExpandConstant('{pf}\Microsoft\Edge\Application\msedge.exe')) then
    Result := ExpandConstant('{pf}\Microsoft\Edge\Application\msedge.exe')
  else if FileExists(ExpandConstant('{localappdata}\Microsoft\Edge\Application\msedge.exe')) then
    Result := ExpandConstant('{localappdata}\Microsoft\Edge\Application\msedge.exe');
end;

function ChromeExePath: String;
var
  P: String;
begin
  Result := '';
  if RegQueryStringValue(HKCU, 'SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe', '', P) and FileExists(P) then
    Result := P
  else if RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe', '', P) and FileExists(P) then
    Result := P
  else if FileExists(ExpandConstant('{pf}\Google\Chrome\Application\chrome.exe')) then
    Result := ExpandConstant('{pf}\Google\Chrome\Application\chrome.exe')
  else if FileExists(ExpandConstant('{pf32}\Google\Chrome\Application\chrome.exe')) then
    Result := ExpandConstant('{pf32}\Google\Chrome\Application\chrome.exe')
  else if FileExists(ExpandConstant('{localappdata}\Google\Chrome\Application\chrome.exe')) then
    Result := ExpandConstant('{localappdata}\Google\Chrome\Application\chrome.exe');
end;

function GetEdgeExe(Param: String): String;
begin
  Result := EdgeExePath;
end;

function GetChromeExe(Param: String): String;
begin
  Result := ChromeExePath;
end;

function HasEdgeExe: Boolean;
begin
  Result := EdgeExePath <> '';
end;

function HasChromeExe: Boolean;
begin
  Result := ChromeExePath <> '';
end;

{ Per-user external-extension registration (no admin, no developer mode):
  Edge/Chrome read HKCU\Software\...\Extensions\<id> at startup and install
  the local CRX. The browser still asks the user to flip the extension switch
  once, because it is not from the browser's own store. }
procedure RegisterExtKeys;
var
  Crx: String;
begin
  Crx := ExpandConstant('{app}\extension\Lensing.crx');
  if not FileExists(Crx) then exit;
  RegWriteStringValue(HKCU, 'Software\Microsoft\Edge\Extensions\' + '{#ExtId}', 'path', Crx);
  RegWriteStringValue(HKCU, 'Software\Microsoft\Edge\Extensions\' + '{#ExtId}', 'version', '{#ExtVersion}');
  RegWriteStringValue(HKCU, 'Software\Google\Chrome\Extensions\' + '{#ExtId}', 'path', Crx);
  RegWriteStringValue(HKCU, 'Software\Google\Chrome\Extensions\' + '{#ExtId}', 'version', '{#ExtVersion}');
end;

{ Only drop a registration that is ours or already broken: another copy
  installed in a different folder may own it. }
procedure RemoveExtKey(Key: String);
var
  Crx: String;
begin
  if RegQueryStringValue(HKCU, Key, 'path', Crx) and
     (CompareText(Crx, ExpandConstant('{app}\extension\Lensing.crx')) <> 0) and
     FileExists(Crx) then exit;
  RegDeleteKeyIncludingSubkeys(HKCU, Key);
end;

procedure RemoveExtKeys;
begin
  RemoveExtKey('Software\Microsoft\Edge\Extensions\' + '{#ExtId}');
  RemoveExtKey('Software\Google\Chrome\Extensions\' + '{#ExtId}');
end;

function IsLensingRunning: Boolean;
var
  Mutex: THandle;
begin
  { 主窗口标题会随界面语言翻译，不能只按中文标题找；Lensing 运行期间一直持有单实例互斥体 LensingAppGUI。 }
  Mutex := OpenMutexW($00100000, False, 'LensingAppGUI');
  if Mutex <> 0 then
  begin
    CloseHandle(Mutex);
    Result := True;
    exit;
  end;
  Result := (FindWindowW('', 'Lensing 下载管理器') <> 0) or
            (FindWindowW('LensingMainWnd', '') <> 0) or
            (FindWindowW('TurboGetMainWnd', '') <> 0);
end;

#if LiteBuild == "1"
function HasDotNet10Desktop: Boolean;
var
  Names: TArrayOfString;
  I: Integer;
  FindRec: TFindRec;
  Root: String;
begin
  Result := False;
  if RegGetSubkeyNames(HKLM, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Names) then
    for I := 0 to GetArrayLength(Names) - 1 do
      if Pos('10.', Names[I]) = 1 then begin Result := True; exit; end;
  if RegGetSubkeyNames(HKLM, 'SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Names) then
    for I := 0 to GetArrayLength(Names) - 1 do
      if Pos('10.', Names[I]) = 1 then begin Result := True; exit; end;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), FindRec) then
  begin
    FindClose(FindRec);
    Result := True;
    exit;
  end;
  Root := GetEnv('DOTNET_ROOT');
  if (Root <> '') and FindFirst(AddBackslash(Root) + 'shared\Microsoft.WindowsDesktop.App\10.*', FindRec) then
  begin
    FindClose(FindRec);
    Result := True;
  end;
end;
#endif

function InitializeSetup: Boolean;
var
  ErrorCode: Integer;
begin
  Result := True;
#if LiteBuild == "1"
  if not HasDotNet10Desktop then
  begin
    if not WizardSilent then
    begin
      if MsgBox('这是精简版安装包：需要先安装 .NET 10 Desktop Runtime（约 55 MB，微软官方免费）。' + #13#10#13#10 +
                '点“是”打开官方下载页（装好运行时后再重新运行本安装包）；点“否”退出。',
                mbConfirmation, MB_YESNO) = IDYES then
        ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/10.0', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
    end;
    Result := False;
    exit;
  end;
#endif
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

    { Install / update (or remove) the browser extension registration. }
    if WizardIsTaskSelected('browserext') then
      RegisterExtKeys
    else
      RemoveExtKeys;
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
    RemoveExtKeys;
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
      DeleteFile(AppDir + '\Lensing.db');
      DeleteFile(AppDir + '\Lensing.db-wal');
      DeleteFile(AppDir + '\Lensing.db-shm');
      DeleteFile(AppDir + '\Lensing.log.jsonl');
      DeleteFile(AppDir + '\Lensing.log.jsonl.1');
      DeleteFile(AppDir + '\app.log');
      DeleteFile(AppDir + '\app.log.1');
      DeleteFile(AppDir + '\gui.log');
    end;
  end;
end;
