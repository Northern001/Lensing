; TurboGet per-user installer (NSIS 3 / MUI2).
; Build: makensis /DAPP_VERSION=1.0.0 /DAPP_VERSION4=1.0.0.0 installer\TurboGet.nsi

Unicode true
!include "MUI2.nsh"

!ifndef APP_VERSION
  !define APP_VERSION "1.0.0"
!endif
!ifndef APP_VERSION4
  !define APP_VERSION4 "1.0.0.0"
!endif

Name "TurboGet ${APP_VERSION}"
Caption "TurboGet ${APP_VERSION} Setup"
OutFile "..\dist\TurboGet-${APP_VERSION}-setup.exe"
InstallDir "$LOCALAPPDATA\Programs\TurboGet"
InstallDirRegKey HKCU "Software\TurboGet" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 32
VIProductVersion "${APP_VERSION4}"
VIAddVersionKey "ProductName" "TurboGet"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "FileVersion" "${APP_VERSION}"
VIAddVersionKey "CompanyName" "Northern001"
VIAddVersionKey "FileDescription" "TurboGet desktop download manager"
VIAddVersionKey "LegalCopyright" "MIT License"

!define MUI_ABORTWARNING
!define MUI_ICON "..\src\app.ico"
!define MUI_UNICON "..\src\app.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\turboget-gui.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch TurboGet"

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
  FindWindow $0 "TurboGetMainWnd"
  StrCmp $0 0 done
  MessageBox MB_OK|MB_ICONEXCLAMATION "TurboGet is running. Please exit it before installing (or updating)."
  Abort
done:
FunctionEnd

Function un.onInit
  FindWindow $0 "TurboGetMainWnd"
  StrCmp $0 0 done
  MessageBox MB_OK|MB_ICONEXCLAMATION "TurboGet is running. Please exit it before uninstalling."
  Abort
done:
FunctionEnd

Section "TurboGet (required)" SEC_CORE
  SectionIn RO
  SetOutPath "$INSTDIR"
  File "..\turboget.exe"
  File "..\turboget-gui.exe"
  File "..\README.md"
  File "..\LICENSE"
  File "..\CHANGELOG.md"
  File "..\start-server.bat"
  File "..\docs\portable-quickstart.txt"

  WriteUninstaller "$INSTDIR\uninstall.exe"

  CreateDirectory "$SMPROGRAMS\TurboGet"
  CreateShortcut "$SMPROGRAMS\TurboGet\TurboGet.lnk" "$INSTDIR\turboget-gui.exe"
  CreateShortcut "$SMPROGRAMS\TurboGet\Uninstall.lnk" "$INSTDIR\uninstall.exe"

  WriteRegStr HKCU "Software\TurboGet" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TurboGet" "DisplayName" "TurboGet"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TurboGet" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TurboGet" "Publisher" "Northern001"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TurboGet" "DisplayIcon" "$INSTDIR\turboget-gui.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TurboGet" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TurboGet" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TurboGet" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TurboGet" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TurboGet" "NoRepair" 1
SectionEnd

Section "Desktop shortcut" SEC_DESKTOP
  CreateShortcut "$DESKTOP\TurboGet.lnk" "$INSTDIR\turboget-gui.exe"
SectionEnd

Section "Uninstall"
  Delete "$SMPROGRAMS\TurboGet\TurboGet.lnk"
  Delete "$SMPROGRAMS\TurboGet\Uninstall.lnk"
  RMDir "$SMPROGRAMS\TurboGet"
  Delete "$DESKTOP\TurboGet.lnk"

  ; Keep user data by default in silent mode; ask in the interactive uninstaller.
  IfSilent keep_data
  MessageBox MB_YESNO|MB_ICONQUESTION "Also delete TurboGet settings, task list and log?" IDNO keep_data
  Delete "$INSTDIR\TurboGet.ini"
  Delete "$INSTDIR\TurboGet.tasks"
  Delete "$INSTDIR\TurboGet.tasks.tmp.*"
  Delete "$INSTDIR\gui.log"
keep_data:

  Delete "$INSTDIR\turboget.exe"
  Delete "$INSTDIR\turboget-gui.exe"
  Delete "$INSTDIR\README.md"
  Delete "$INSTDIR\LICENSE"
  Delete "$INSTDIR\CHANGELOG.md"
  Delete "$INSTDIR\start-server.bat"
  Delete "$INSTDIR\portable-quickstart.txt"
  Delete "$INSTDIR\uninstall.exe"
  RMDir "$INSTDIR"

  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TurboGet"
  DeleteRegKey HKCU "Software\TurboGet"
SectionEnd
