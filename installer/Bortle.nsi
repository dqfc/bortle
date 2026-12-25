; Builds the Bortle installer:
;   makensis -DVERSION=1.0.0 -DSOURCE=<published app folder> -DOUTFILE=<installer.exe> Bortle.nsi
; Installs for the current user, so no administrator rights are needed.

Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "WinVer.nsh"
!include "x64.nsh"

!ifndef VERSION
  !define VERSION "1.0.0"
!endif
!ifndef SOURCE
  !define SOURCE "..\publish"
!endif
!ifndef OUTFILE
  !define OUTFILE "BortleSetup.exe"
!endif
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Bortle"

Name "Bortle"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\Bortle"
InstallDirRegKey HKCU "Software\Bortle" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
ManifestDPIAware true

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Bortle"
VIAddVersionKey "FileDescription" "Bortle Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "GNU General Public License v3"

!define MUI_ICON "..\src\Bortle\Bortle.ico"
!define MUI_UNICON "..\src\Bortle\Bortle.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\app\Bortle.exe"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "..\LICENSE"
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

; Succeeds only if Bortle.exe is not running: Windows refuses to open a running program for writing.
!macro WaitUntilClosed
  retry:
  IfFileExists "$INSTDIR\app\Bortle.exe" 0 closed
  ClearErrors
  FileOpen $0 "$INSTDIR\app\Bortle.exe" a
  IfErrors 0 release
  MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "Bortle is running. Close it, then choose Retry." /SD IDCANCEL IDRETRY retry
  SetErrorLevel 2
  Quit
  release:
  FileClose $0
  closed:
!macroend

Function .onInit
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
    MessageBox MB_OK|MB_ICONSTOP "Bortle needs 64-bit Windows 10 or later." /SD IDOK
    SetErrorLevel 3
    Quit
  ${EndIf}
FunctionEnd

Section "Bortle" SecMain
  SectionIn RO
  !insertmacro WaitUntilClosed
  ; Files live in their own subfolder, so an upgrade or uninstall can clear them out without
  ; touching anything else in the chosen folder. Only a folder that holds Bortle is cleared.
  ${If} ${FileExists} "$INSTDIR\app\Bortle.exe"
    RMDir /r "$INSTDIR\app"
  ${EndIf}
  SetOutPath "$INSTDIR\app"
  File /r "${SOURCE}\*.*"
  SetOutPath "$INSTDIR"
  File "..\LICENSE"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\Bortle.lnk" "$INSTDIR\app\Bortle.exe"

  WriteRegStr HKCU "Software\Bortle" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "Bortle"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "Bortle"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\app\Bortle.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" "$0"
SectionEnd

Section "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\Bortle.lnk" "$INSTDIR\app\Bortle.exe"
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} "The Bortle program."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "Adds a shortcut to the desktop."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; The library, settings and music are the user's, so they are left in place.
Section "Uninstall"
  !insertmacro WaitUntilClosed
  ${If} ${FileExists} "$INSTDIR\app\Bortle.exe"
    RMDir /r "$INSTDIR\app"
  ${EndIf}
  Delete "$INSTDIR\LICENSE"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\Bortle.lnk"
  Delete "$DESKTOP\Bortle.lnk"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
  DeleteRegKey HKCU "Software\Bortle"
SectionEnd
