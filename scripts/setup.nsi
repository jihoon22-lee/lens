Unicode true
RequestExecutionLevel user
ManifestDPIAware true
!include MUI2.nsh
!include LogicLib.nsh
!include x64.nsh
!ifndef ID
  !define ID "LensWidgets"
!endif
!ifndef HOSTNAME
  !define HOSTNAME "io.github.lens.widgets"
!endif
!ifndef SHORTCUT
  !define SHORTCUT "lens · 웹 위젯"
!endif
!define NTKEY "Software\Google\Chrome\NativeMessagingHosts\${HOSTNAME}"
!define EDGENTKEY "Software\Microsoft\Edge\NativeMessagingHosts\${HOSTNAME}"
!define UNKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${ID}"
!define STARTUP "Software\Microsoft\Windows\CurrentVersion\Run"
Name "lens"
OutFile "lens-package.exe"
InstallDir "$LOCALAPPDATA\Programs\${ID}"
SetCompressor /SOLID lzma
SetCompressorDictSize 16
!define MUI_ICON "lens.ico"
!define MUI_UNICON "lens.ico"
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\app\Lens.exe"
!define MUI_FINISHPAGE_TEXT "시작 메뉴에서 lens를 열 수 있습니다. Chrome 확장은 선택 기능입니다. 앱 설정에서 설치 방법을 확인하세요."
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Korean"

!macro CheckClosed
  SetRegView 64
  SetShellVarContext current
  System::Call 'kernel32::OpenMutexW(i 0x100000,i 0,w "Local\${ID}.App.Running")p.r1'
  ${If} $1 != 0
    System::Call 'kernel32::CloseHandle(p r1)'
    MessageBox MB_YESNO|MB_ICONQUESTION "lens가 실행 중입니다. 안전하게 종료하고 계속할까요?" /SD IDYES IDYES +2
    Abort
    System::Call 'kernel32::OpenEventW(i 0x0002,i 0,w "Local\${ID}.App.Quit")p.r2'
    ${If} $2 != 0
      System::Call 'kernel32::SetEvent(p r2)'
      System::Call 'kernel32::CloseHandle(p r2)'
      StrCpy $3 0
      ${DoWhile} $3 < 20
        Sleep 250
        System::Call 'kernel32::OpenMutexW(i 0x100000,i 0,w "Local\${ID}.App.Running")p.r1'
        ${If} $1 == 0
          ${ExitDo}
        ${EndIf}
        System::Call 'kernel32::CloseHandle(p r1)'
        IntOp $3 $3 + 1
      ${Loop}
    ${EndIf}
    System::Call 'kernel32::OpenMutexW(i 0x100000,i 0,w "Local\${ID}.App.Running")p.r1'
    ${If} $1 != 0
      System::Call 'kernel32::CloseHandle(p r1)'
      MessageBox MB_ICONEXCLAMATION "트레이에서 lens를 종료한 후 다시 실행해 주세요." /SD IDOK
      Abort
    ${EndIf}
  ${EndIf}
!macroend
Var Previous
Var PreviousBuild
Var PreviousHost
Var PreviousEdgeHost
Var Existing

; The new package cannot know which files were shipped by an older build.
; The inventory contains only unchanged payload files, relative to the owned app directory.
!macro Inventory folder fail
  InitPluginsDir
  nsExec::ExecToLog '"$INSTDIR\${folder}\Lens.Native.exe" --installed-files "$PLUGINSDIR\lens-files.lst"'
  Pop $1
  StrCmp $1 "0" +2
  Goto ${fail}
!macroend
!macro RemoveOwned folder
  ClearErrors
  FileOpen $1 "$PLUGINSDIR\lens-files.lst" r
  ${IfNot} ${Errors}
    ${Do}
      ClearErrors
      FileReadUTF16LE $1 $2
      ${If} ${Errors}
        ${ExitDo}
      ${EndIf}
      StrCpy $3 $2 1
      StrCpy $4 $2 -2 1
      ${If} $3 == "F"
        Delete "${folder}\$4"
      ${ElseIf} $3 == "D"
        RMDir "${folder}\$4"
      ${EndIf}
    ${Loop}
    FileClose $1
    RMDir "${folder}"
  ${EndIf}
!macroend
!macro Unregister
  ReadRegStr $1 HKCU "${NTKEY}" ""
  ${If} $1 == "$INSTDIR\app\host.json"
    DeleteRegValue HKCU "${NTKEY}" ""
    DeleteRegKey /ifempty HKCU "${NTKEY}"
  ${EndIf}
  ReadRegStr $1 HKCU "${EDGENTKEY}" ""
  ${If} $1 == "$INSTDIR\app\host.json"
    DeleteRegValue HKCU "${EDGENTKEY}" ""
    DeleteRegKey /ifempty HKCU "${EDGENTKEY}"
  ${EndIf}
  DeleteRegValue HKCU "${UNKEY}" "DisplayName"
  DeleteRegValue HKCU "${UNKEY}" "DisplayVersion"
  DeleteRegValue HKCU "${UNKEY}" "Publisher"
  DeleteRegValue HKCU "${UNKEY}" "InstallLocation"
  DeleteRegValue HKCU "${UNKEY}" "DisplayIcon"
  DeleteRegValue HKCU "${UNKEY}" "UninstallString"
  DeleteRegValue HKCU "${UNKEY}" "NoModify"
  DeleteRegValue HKCU "${UNKEY}" "NoRepair"
  DeleteRegValue HKCU "${UNKEY}" "OwnShortcut"
  DeleteRegKey /ifempty HKCU "${UNKEY}"
!macroend

Function .onInit
  !insertmacro CheckClosed
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Windows 11 x64가 필요합니다." /SD IDOK
    Abort
  ${EndIf}
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\${ID}"
  ReadRegStr $1 HKCU "${NTKEY}" ""
  ${If} $1 != ""
  ${AndIf} $1 != "$INSTDIR\app\host.json"
    MessageBox MB_ICONSTOP "기존 Chrome 확장 연결이 다른 설치를 가리키고 있습니다." /SD IDOK
    Abort
  ${EndIf}
  ReadRegStr $1 HKCU "${EDGENTKEY}" ""
  ${If} $1 != ""
  ${AndIf} $1 != "$INSTDIR\app\host.json"
    MessageBox MB_ICONSTOP "기존 Edge 확장 연결이 다른 설치를 가리키고 있습니다." /SD IDOK
    Abort
  ${EndIf}
  ReadRegStr $0 HKCU "${UNKEY}" "InstallLocation"
  ${If} $0 != ""
  ${AndIf} $0 != "$INSTDIR"
    Abort
  ${EndIf}
  IfFileExists "$INSTDIR\*.*" checkOwner ready
  checkOwner:
  StrCmp $0 "$INSTDIR" 0 conflict
  IfFileExists "$INSTDIR\app\.lens-install" ready conflict
  conflict:
    MessageBox MB_ICONSTOP "설치 폴더에 다른 파일이 있습니다. 덮어쓰지 않았습니다." /SD IDOK
    Abort
  ready:
  IfFileExists "$INSTDIR\incoming\*.*" conflict
  IfFileExists "$INSTDIR\uninstall.previous" conflict
  StrCpy $Existing "0"
  ReadRegStr $PreviousBuild HKCU "${UNKEY}" "DisplayVersion"
  ReadRegStr $PreviousHost HKCU "${NTKEY}" ""
  ReadRegStr $PreviousEdgeHost HKCU "${EDGENTKEY}" ""
  IfFileExists "$INSTDIR\app\.lens-install" installed fresh
  fresh:
    StrCmp $PreviousHost "" +2
    Goto conflict
    StrCmp $PreviousEdgeHost "" +2
    Goto conflict
    StrCmp $0 "" checked conflict
  installed:
    StrCpy $Existing "1"
    System::Call 'kernel32::GetTickCount() i.r2'
    StrCpy $Previous "$INSTDIR\preserved-$2"
    IfFileExists "$Previous\*.*" conflict
  checked:
FunctionEnd
Function un.onInit
  !insertmacro CheckClosed
  ReadRegStr $0 HKCU "${UNKEY}" "InstallLocation"
  StrCmp $0 "$INSTDIR" +2 0
  Abort
  IfFileExists "$INSTDIR\app\.lens-install" +2 0
  Abort
FunctionEnd
Section "lens"
  SetOutPath "$INSTDIR\incoming"
  File /r "payload\*"
  SetOutPath "$INSTDIR"
  ${If} $Existing == "1"
    !insertmacro Inventory "incoming" failed
    ClearErrors
    Rename "$INSTDIR\app" "$Previous"
    IfErrors failed
    IfFileExists "$INSTDIR\uninstall.exe" 0 switch
    Rename "$INSTDIR\uninstall.exe" "$INSTDIR\uninstall.previous"
    IfErrors rollback
  ${EndIf}
  switch:
  ClearErrors
  Rename "$INSTDIR\incoming" "$INSTDIR\app"
  IfErrors rollback
  WriteUninstaller "$INSTDIR\uninstall.exe"
  IfErrors rollbacknew
  WriteRegStr HKCU "${NTKEY}" "" "$INSTDIR\app\host.json"
  WriteRegStr HKCU "${EDGENTKEY}" "" "$INSTDIR\app\host.json"
  WriteRegStr HKCU "${UNKEY}" "DisplayName" "lens · 웹 위젯"
  WriteRegStr HKCU "${UNKEY}" "DisplayVersion" "${BUILD}"
  WriteRegStr HKCU "${UNKEY}" "Publisher" "Jihoon Lee"
  WriteRegStr HKCU "${UNKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNKEY}" "DisplayIcon" "$INSTDIR\app\Lens.exe"
  WriteRegStr HKCU "${UNKEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegDWORD HKCU "${UNKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNKEY}" "NoRepair" 1
  IfErrors registrationFailed
  IfFileExists "$SMPROGRAMS\${SHORTCUT}.lnk" registered
  CreateShortcut "$SMPROGRAMS\${SHORTCUT}.lnk" "$INSTDIR\app\Lens.exe"
  IfErrors registrationFailed
  WriteRegDWORD HKCU "${UNKEY}" "OwnShortcut" 1
  IfErrors 0 registered
  Delete "$SMPROGRAMS\${SHORTCUT}.lnk"
  Goto registrationFailed
  registered:
  ${If} $Existing == "1"
    Delete "$INSTDIR\uninstall.previous"
    !insertmacro RemoveOwned "$Previous"
  ${EndIf}
  Goto done
  registrationFailed:
  ${If} $Existing == "1"
    WriteRegStr HKCU "${UNKEY}" "DisplayVersion" "$PreviousBuild"
    ${If} $PreviousHost == ""
      DeleteRegValue HKCU "${NTKEY}" ""
      DeleteRegKey /ifempty HKCU "${NTKEY}"
    ${EndIf}
    ${If} $PreviousEdgeHost == ""
      DeleteRegValue HKCU "${EDGENTKEY}" ""
      DeleteRegKey /ifempty HKCU "${EDGENTKEY}"
    ${EndIf}
  ${Else}
    !insertmacro Unregister
  ${EndIf}
  rollbacknew:
  Delete "$INSTDIR\uninstall.exe"
  Rename "$INSTDIR\app" "$INSTDIR\incoming"
  rollback:
  ${If} $Existing == "1"
    Rename "$Previous" "$INSTDIR\app"
    IfFileExists "$INSTDIR\uninstall.previous" 0 failed
    Rename "$INSTDIR\uninstall.previous" "$INSTDIR\uninstall.exe"
  ${EndIf}
  failed:
  StrCpy $0 "$INSTDIR\incoming"
  !include "remove.nsh"
  RMDir "$INSTDIR"
  Abort "설치 파일을 교체하지 못했습니다. 앱을 종료하고 다시 시도하세요."
  done:
  ClearErrors
SectionEnd

Section "Uninstall"
  !insertmacro Inventory "app" invalid
  ReadRegDWORD $1 HKCU "${UNKEY}" "OwnShortcut"
  ${If} $1 == 1
    Delete "$SMPROGRAMS\${SHORTCUT}.lnk"
  ${EndIf}
  !insertmacro Unregister
  DeleteRegKey HKCU "Software\Classes\AppUserModelId\JihoonLee.${ID}"
  !if "${ID}" == "LensWidgets"
    ReadRegStr $1 HKCU "${STARTUP}" "LensDesktopWidgets"
    ${If} $1 == '"$INSTDIR\app\Lens.exe" --tray'
      DeleteRegValue HKCU "${STARTUP}" "LensDesktopWidgets"
    ${EndIf}
  !endif
  !insertmacro RemoveOwned "$INSTDIR\app"
  Delete "$INSTDIR\uninstall.exe"
  RMDir "$INSTDIR"
  ClearErrors
  Goto removed
  invalid:
  Abort "설치 파일 목록을 확인할 수 없어 제거하지 않았습니다."
  removed:
SectionEnd
