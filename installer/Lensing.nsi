; Lensing per-user installer (NSIS 3 / MUI2).
; Build: dotnet publish ... -o dist\app-1.1.17; make; makensis /DAPP_VERSION=1.1.17 /DAPP_VERSION4=1.1.17.0 installer\Lensing.nsi

Unicode true
!include "MUI2.nsh"

!ifndef APP_VERSION
  !define APP_VERSION "1.1.17"
!endif
!ifndef APP_VERSION4
  !define APP_VERSION4 "1.1.17.0"
!endif
!define APPDIR "..\dist\app-${APP_VERSION}"

Name "Lensing ${APP_VERSION}"
Caption "Lensing ${APP_VERSION} Setup"
OutFile "..\dist\Lensing-${APP_VERSION}-setup.exe"
InstallDir "$LOCALAPPDATA\Programs\Lensing"
InstallDirRegKey HKCU "Software\Lensing" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 32
VIProductVersion "${APP_VERSION4}"
VIAddVersionKey "ProductName" "Lensing"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "FileVersion" "${APP_VERSION}"
VIAddVersionKey "CompanyName" "Northern001"
VIAddVersionKey "FileDescription" "Lensing desktop download manager"
VIAddVersionKey "LegalCopyright" "MIT License"

!define MUI_ABORTWARNING
!define MUI_ICON "..\src\app.ico"
!define MUI_UNICON "..\src\app.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\lensing-gui.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch Lensing"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "..\LICENSE"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "English"

Function .onInit
  FindWindow $0 "" "Lensing 下载管理器"
  StrCmp $0 0 check_legacy
  IfSilent busy_silent
  MessageBox MB_OK|MB_ICONEXCLAMATION "Lensing is running. Please exit it before installing (or updating)."
busy_silent:
  Abort
check_legacy:
  FindWindow $0 "LensingMainWnd"
  StrCmp $0 0 check_turboget
  IfSilent legacy_silent
  MessageBox MB_OK|MB_ICONEXCLAMATION "An older Lensing is running. Please exit it before installing (or updating)."
legacy_silent:
  Abort
check_turboget:
  FindWindow $0 "TurboGetMainWnd"
  StrCmp $0 0 done
  IfSilent turboget_silent
  MessageBox MB_OK|MB_ICONEXCLAMATION "An older TurboGet is running. Please exit it before installing Lensing."
turboget_silent:
  Abort
done:
FunctionEnd

Function un.onInit
  FindWindow $0 "" "Lensing 下载管理器"
  StrCmp $0 0 check_legacy
  IfSilent busy_silent
  MessageBox MB_OK|MB_ICONEXCLAMATION "Lensing is running. Please exit it before uninstalling."
busy_silent:
  Abort
check_legacy:
  FindWindow $0 "LensingMainWnd"
  StrCmp $0 0 done
  IfSilent legacy_silent
  MessageBox MB_OK|MB_ICONEXCLAMATION "Lensing is running. Please exit it before uninstalling."
legacy_silent:
  Abort
done:
FunctionEnd

Section "Lensing (required)" SEC_CORE
  SectionIn RO
  SetOutPath "$INSTDIR"
  File "..\lensing.exe"
  File "${APPDIR}\lensing-gui.exe"
  File "..\README.md"
  File "..\LICENSE"
  File "..\CHANGELOG.md"
  File "..\start-server.bat"
  File "..\docs\portable-quickstart.txt"
  SetOutPath "$INSTDIR\extractors"
  File "..\extractors\ytdlp.py"
  SetOutPath "$INSTDIR"

  ; One-time migration from a 1.0.0 TurboGet per-user install (if present).
  IfFileExists "$INSTDIR\Lensing.ini" done_ini
  IfFileExists "$LOCALAPPDATA\Programs\TurboGet\TurboGet.ini" 0 done_ini
  CopyFiles /SILENT "$LOCALAPPDATA\Programs\TurboGet\TurboGet.ini" "$INSTDIR\Lensing.ini"
done_ini:
  IfFileExists "$INSTDIR\Lensing.tasks" done_tasks
  IfFileExists "$LOCALAPPDATA\Programs\TurboGet\TurboGet.tasks" 0 done_tasks
  CopyFiles /SILENT "$LOCALAPPDATA\Programs\TurboGet\TurboGet.tasks" "$INSTDIR\Lensing.tasks"
done_tasks:

  WriteUninstaller "$INSTDIR\uninstall.exe"

  CreateDirectory "$SMPROGRAMS\Lensing"
  CreateShortcut "$SMPROGRAMS\Lensing\Lensing.lnk" "$INSTDIR\lensing-gui.exe"
  CreateShortcut "$SMPROGRAMS\Lensing\Uninstall.lnk" "$INSTDIR\uninstall.exe"

  WriteRegStr HKCU "Software\Lensing" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Lensing" "DisplayName" "Lensing"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Lensing" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Lensing" "Publisher" "Northern001"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Lensing" "DisplayIcon" "$INSTDIR\lensing-gui.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Lensing" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Lensing" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Lensing" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Lensing" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Lensing" "NoRepair" 1
SectionEnd

Section "Desktop shortcut" SEC_DESKTOP
  CreateShortcut "$DESKTOP\Lensing.lnk" "$INSTDIR\lensing-gui.exe"
SectionEnd

Section "Uninstall"
  Delete "$SMPROGRAMS\Lensing\Lensing.lnk"
  Delete "$SMPROGRAMS\Lensing\Uninstall.lnk"
  RMDir "$SMPROGRAMS\Lensing"
  Delete "$DESKTOP\Lensing.lnk"

  ; Keep user data by default in silent mode; ask in the interactive uninstaller.
  IfSilent keep_data
  MessageBox MB_YESNO|MB_ICONQUESTION "Also delete Lensing settings, task list and log?" IDNO keep_data
  Delete "$INSTDIR\Lensing.ini"
  Delete "$INSTDIR\Lensing.tasks"
  Delete "$INSTDIR\Lensing.tasks.tmp.*"
  Delete "$INSTDIR\Lensing.tasks.json"
  Delete "$INSTDIR\Lensing.tasks.json.tmp.*"
keep_data:

  ; Native messaging registration points at the program files; always remove it.
  Delete "$INSTDIR\com.lensing.host.json"
  Delete "$INSTDIR\com.turboget.host.json"
  DeleteRegKey HKCU "Software\Microsoft\Edge\NativeMessagingHosts\com.lensing.host"
  DeleteRegKey HKCU "Software\Microsoft\Edge\NativeMessagingHosts\com.turboget.host"
  DeleteRegKey HKCU "Software\Google\Chrome\NativeMessagingHosts\com.lensing.host"
  DeleteRegKey HKCU "Software\Google\Chrome\NativeMessagingHosts\com.turboget.host"
  Delete "$INSTDIR\gui.log"
  Delete "$INSTDIR\app.log"

  Delete "$INSTDIR\lensing.exe"
  Delete "$INSTDIR\lensing-gui.exe"
  Delete "$INSTDIR\README.md"
  Delete "$INSTDIR\LICENSE"
  Delete "$INSTDIR\CHANGELOG.md"
  Delete "$INSTDIR\start-server.bat"
  Delete "$INSTDIR\portable-quickstart.txt"
  Delete "$INSTDIR\extractors\ytdlp.py"
  RMDir "$INSTDIR\extractors"
  Delete "$INSTDIR\uninstall.exe"
  RMDir "$INSTDIR"

  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Lensing"
  DeleteRegKey HKCU "Software\Lensing"
SectionEnd
