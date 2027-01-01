Unicode true
RequestExecutionLevel user
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"
!ifdef CLASSIC_IDENTITY
  !ifndef DESKTOP_BUILD
    !error "CLASSIC_IDENTITY requires DESKTOP_BUILD"
  !endif
!endif
!ifdef DESKTOP_BUILD
  !include "DesktopLinks.nsh"
  Var InstallMode
!ifdef CLASSIC_IDENTITY
  !include "WordFunc.nsh"
  Var LegacyUpgrade
  !define PRODUCT "FlyPin"
  !define OTHER_PRODUCT "FlyPin Desktop"
  !define MODEARG " classic-$InstallMode"
!else
  !define PRODUCT "FlyPin Desktop"
  !define OTHER_PRODUCT "FlyPin"
  !define MODEARG " $InstallMode"
!endif
  !macro ReadInstallMode
    StrCpy $InstallMode "registered"
    ${GetParameters} $0
    ClearErrors
    ${GetOptions} $0 "/NOREG" $1
    ${IfNot} ${Errors}
      StrCpy $InstallMode "isolated"
    ${EndIf}
    ClearErrors
  !macroend
!else
  !define PRODUCT "FlyPin"
  !define MODEARG ""
!endif
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${PRODUCT}"
Name "${PRODUCT}"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\${PRODUCT}"
InstallDirRegKey HKCU "${KEY}" "InstallLocation"
Icon "..\assets\flypin.ico"
UninstallIcon "..\assets\flypin.ico"
SetCompressor /FINAL zlib
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${PRODUCT}"
VIAddVersionKey "FileDescription" "${PRODUCT} 安装程序"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "RoamerFly"

!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_COMPONENTS
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

!macro GuardSetup
  ; Keep the handle until this process exits, including shortcut and registry changes.
  System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Local\FlyPin.Windows.Setup") p.r0 ?e'
  Pop $1
  ${If} $0 == 0
  ${OrIf} $1 == 183
    SetErrorLevel 1
    MessageBox MB_OK "另一个 FlyPin 安装或卸载程序正在运行。请在完成后重试。" /SD IDOK
    Abort
  ${EndIf}
!macroend

Function .onInit
  !insertmacro GuardSetup
  !ifdef DESKTOP_BUILD
    !insertmacro ReadInstallMode
  !endif
  ${IfNot} ${RunningX64}
    MessageBox MB_OK "FlyPin 需要 64 位 Windows。" /SD IDOK
    Abort
  ${EndIf}
  SetRegView 32
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} $0 < 528040
    MessageBox MB_OK "请先安装 .NET Framework 4.8。" /SD IDOK
    Abort
  ${EndIf}
FunctionEnd

Section "${PRODUCT}"
  SetShellVarContext current
  !ifdef DESKTOP_BUILD
    ReadRegStr $0 HKCU "${KEY}" "InstallLocation"
    ReadRegStr $1 HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${OTHER_PRODUCT}" "InstallLocation"
    ${If} $INSTDIR == "$LOCALAPPDATA\Programs\${OTHER_PRODUCT}"
    ${OrIf} $INSTDIR == $1
      SetErrorLevel 1
      MessageBox MB_OK "此位置属于 ${OTHER_PRODUCT}，请使用其他目录。" /SD IDOK
      Abort
    ${EndIf}
    ${If} $InstallMode == "isolated"
      ${If} $INSTDIR == "$LOCALAPPDATA\Programs\${PRODUCT}"
      ${OrIf} $INSTDIR == $0
        SetErrorLevel 1
        Abort
      ${EndIf}
    ${ElseIf} $0 != ""
    ${AndIf} $0 != $INSTDIR
      MessageBox MB_OK "请先卸载其他位置的 ${PRODUCT}，或使用原安装位置。" /SD IDOK
      SetErrorLevel 1
      Abort
    ${EndIf}
    !ifdef CLASSIC_IDENTITY
      ; Keep internal 0.x candidates away from the installed 1.0.1 product.
      ; The helper independently verifies registration and all legacy files.
      StrCpy $LegacyUpgrade ""
      ${If} $InstallMode == "registered"
        System::Call 'advapi32::RegOpenKeyExW(p 0x80000001, w "${KEY}", i 0, i 0x20219, *p .r2) i.r1'
        ${If} $1 == 0
          System::Call 'advapi32::RegCloseKey(p r2)'
          ReadRegStr $2 HKCU "${KEY}" "DisplayVersion"
          ${If} $2 == "1.0.1"
            ${VersionCompare} "${VERSION}" "1.0.1" $3
            ${If} $3 != 1
              SetErrorLevel 1
              MessageBox MB_OK "现有 FlyPin 1.0.1 需要使用更高版本的安装包升级。" /SD IDOK
              Abort
            ${EndIf}
            StrCpy $LegacyUpgrade " --from-1.0.1"
            Goto classicReady
          ${EndIf}
          IfFileExists "$INSTDIR\.flypin-desktop-install" classicReady
          IfFileExists "$INSTDIR\.flypin-install\pending" classicReady
          SetErrorLevel 1
          MessageBox MB_OK "无法确认现有 FlyPin 的安装归属。本安装包不支持直接覆盖旧版。" /SD IDOK
          Abort
        ${ElseIf} $1 != 2
          SetErrorLevel 1
          Abort
        ${EndIf}
        classicReady:
      ${EndIf}
    !endif
  !endif
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  SetOverwrite on
  ClearErrors
  File /oname=InstallTransaction.exe "${HELPER}"
  SetOutPath "$PLUGINSDIR\payload"
  File /r "${PAYLOAD}\*"
  WriteUninstaller "$PLUGINSDIR\payload\Uninstall.exe"
  IfErrors failed
  SetOutPath "$PLUGINSDIR"
  StrCpy $0 1
  !ifdef CLASSIC_IDENTITY
    ExecWait '"$PLUGINSDIR\InstallTransaction.exe" "$PLUGINSDIR\payload" "$INSTDIR\."${MODEARG}$LegacyUpgrade' $0
  !else
    ExecWait '"$PLUGINSDIR\InstallTransaction.exe" "$PLUGINSDIR\payload" "$INSTDIR\."${MODEARG}' $0
  !endif
  IfErrors failed
  StrCmp $0 0 installed
failed:
  SetErrorLevel 1
  MessageBox MB_OK "安装未完成。请退出 FlyPin，检查可用空间和目录权限，再运行同一安装包恢复。请保留安装目录中的临时文件。" /SD IDOK
  Abort
installed:
  SetOutPath "$INSTDIR"
  CreateDirectory "$INSTDIR\env\data"
  CreateDirectory "$INSTDIR\env\temp"
  !ifdef DESKTOP_BUILD
    StrCmp $InstallMode "isolated" skipRegistration
  !endif
  ClearErrors
  WriteRegStr HKCU "${KEY}" "DisplayName" "${PRODUCT}"
  WriteRegStr HKCU "${KEY}" "Publisher" "RoamerFly"
  WriteRegStr HKCU "${KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${KEY}" "DisplayIcon" "$INSTDIR\FlyPin.exe"
  WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  !ifdef DESKTOP_BUILD
    IfErrors registrationFailed
  !endif
  WriteRegStr HKCU "${KEY}" "DisplayVersion" "${VERSION}"
  !ifdef DESKTOP_BUILD
    IfErrors registrationFailed
    !insertmacro CreateDesktopLink "$SMPROGRAMS\${PRODUCT}.lnk"
    !insertmacro CreateDesktopLink "$DESKTOP\${PRODUCT}.lnk"
    Goto skipRegistration
    registrationFailed:
    SetErrorLevel 1
    MessageBox MB_OK "程序文件已安装，但未能写入当前用户的安装信息。请检查权限并使用同一安装包重试。" /SD IDOK
    Abort
    skipRegistration:
  !else
    CreateShortcut "$SMPROGRAMS\${PRODUCT}.lnk" "$INSTDIR\FlyPin.exe"
    CreateShortcut "$DESKTOP\FlyPin.lnk" "$INSTDIR\FlyPin.exe"
  !endif
SectionEnd

!macro RemoveVerb ext
  ReadRegStr $0 HKCU "Software\Classes\SystemFileAssociations\.${ext}\shell\FlyPin.PinImage" "Icon"
  StrCmp $0 '"$INSTDIR\FlyPin.exe",0' 0 +2
    DeleteRegKey HKCU "Software\Classes\SystemFileAssociations\.${ext}\shell\FlyPin.PinImage"
!macroend

!ifdef DESKTOP_BUILD
; Match FlyPin's REG_SZ values only. An empty ReadRegStr result by itself
; does not distinguish an empty string from another type or a read error.
!macro DesktopTextMatches path value expected result
  StrCpy ${result} 0
  ; RegGetValueW can reserve an additional terminator when sizing the buffer.
  ; RegQueryValueExW reports the exact stored type and UTF-16 byte count.
  System::Call 'advapi32::RegOpenKeyExW(p 0x80000001, w "${path}", i 0, i 1, *p .r0) i.r2'
  ${If} $2 = 0
    System::Call 'advapi32::RegQueryValueExW(p r0, w "${value}", p 0, *i .r7, p 0, *i .r1) i.r2'
    System::Call 'advapi32::RegCloseKey(p r0)'
    StrLen $0 '${expected}'
    IntOp $0 $0 + 1
    IntOp $0 $0 * 2
    ${If} $2 = 0
    ${AndIf} $7 = 1
    ${AndIf} $1 = $0
      ClearErrors
      ReadRegStr $0 HKCU "${path}" "${value}"
      ${IfNot} ${Errors}
      ${AndIf} $0 S== '${expected}'
        StrCpy ${result} 1
      ${EndIf}
    ${EndIf}
  ${EndIf}
!macroend

!macro RemoveDesktopOpenWith progId extension
  !insertmacro DesktopTextMatches "Software\Classes\${extension}\OpenWithProgids" "${progId}" "" $3
  ${If} $3 == 1
    DeleteRegValue HKCU "Software\Classes\${extension}\OpenWithProgids" "${progId}"
    DeleteRegKey /ifempty HKCU "Software\Classes\${extension}\OpenWithProgids"
    DeleteRegKey /ifempty HKCU "Software\Classes\${extension}"
  ${EndIf}
!macroend

!macro RemoveDesktopType progId title first second
  !insertmacro DesktopTextMatches "Software\Classes\${progId}" "Owner" "$INSTDIR\FlyPin.exe" $3
  !insertmacro DesktopTextMatches "Software\Classes\${progId}\shell\open\command" "" '"$INSTDIR\FlyPin.exe" "%1"' $4
  ${If} $3 == 1
  ${AndIf} $4 == 1
    !insertmacro RemoveDesktopOpenWith "${progId}" "${first}"
    !if "${second}" != ""
      !insertmacro RemoveDesktopOpenWith "${progId}" "${second}"
    !endif
    ; Preserve custom verbs, labels and unrelated registrations.
    DeleteRegValue HKCU "Software\Classes\${progId}\shell\open\command" ""
    DeleteRegKey /ifempty HKCU "Software\Classes\${progId}\shell\open\command"
    DeleteRegKey /ifempty HKCU "Software\Classes\${progId}\shell\open"
    DeleteRegKey /ifempty HKCU "Software\Classes\${progId}\shell"
    DeleteRegValue HKCU "Software\Classes\${progId}" "Owner"
    !insertmacro DesktopTextMatches "Software\Classes\${progId}" "" "${title}" $3
    ${If} $3 == 1
      DeleteRegValue HKCU "Software\Classes\${progId}" ""
    ${EndIf}
    DeleteRegKey /ifempty HKCU "Software\Classes\${progId}"
  ${EndIf}
!macroend
!endif

Section "un.${PRODUCT} 与运行组件"
  SectionIn RO
  SetShellVarContext current
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  ClearErrors
  File /oname=InstallTransaction.exe "${HELPER}"
  IfErrors unsafe
  StrCpy $0 1
  ExecWait '"$PLUGINSDIR\InstallTransaction.exe" --check-removal "$INSTDIR\."${MODEARG}' $0
  IfErrors unsafe
  StrCmp $0 0 checked
unsafe:
  SetErrorLevel 1
  MessageBox MB_OK "无法确认安装文件的位置。请检查程序目录及运行组件是否已被重定向，恢复后再卸载。" /SD IDOK
  Abort
checked:
  ClearErrors
  Delete "$INSTDIR\FlyPin.exe"
  IfErrors 0 +3
    MessageBox MB_OK "请退出 FlyPin 后再卸载。" /SD IDOK
    Abort
  !include "${CLEANUP}"
  !ifdef DESKTOP_BUILD
    Delete "$INSTDIR\.flypin-desktop-install"
    StrCmp $InstallMode "isolated" skipUnregister
  !endif
  !ifdef DESKTOP_BUILD
    !insertmacro RemoveDesktopLink "$SMPROGRAMS\${PRODUCT}.lnk"
    !insertmacro RemoveDesktopLink "$DESKTOP\${PRODUCT}.lnk"
    !insertmacro DesktopTextMatches "Software\Microsoft\Windows\CurrentVersion\Run" "FlyPin" '"$INSTDIR\FlyPin.exe"' $3
    ${If} $3 == 1
      DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "FlyPin"
    ${EndIf}
    !include "LegacyLinks.nsh"
    !insertmacro RemoveLegacyLinks
    !define IMAGEVERB "Software\Classes\SystemFileAssociations\image\shell\FlyPin.OpenImage"
    ReadRegStr $0 HKCU "${IMAGEVERB}" "Owner"
    ReadRegStr $1 HKCU "${IMAGEVERB}\command" ""
    ${If} $0 == "$INSTDIR\FlyPin.exe"
      ${If} $1 == '"$INSTDIR\FlyPin.exe" --pin-file "%1"'
      ${OrIf} $1 == '"$INSTDIR\FlyPin.exe" "%1"'
        DeleteRegKey HKCU "${IMAGEVERB}"
      ${EndIf}
    ${EndIf}
    !insertmacro RemoveDesktopType "FlyPin.Desktop.Document" "FlyPin 截图记录" ".flypin" ""
    !insertmacro RemoveDesktopType "FlyPin.Desktop.Video" "FlyPin 视频" ".mp4" ".webm"
  !else
  Delete "$SMPROGRAMS\${PRODUCT}.lnk"
  Delete "$DESKTOP\FlyPin.lnk"
  ReadRegStr $0 HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "FlyPin"
  StrCmp $0 '"$INSTDIR\FlyPin.exe" --tray' 0 +2
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "FlyPin"
  !insertmacro RemoveVerb jpg
  !insertmacro RemoveVerb jpeg
  !insertmacro RemoveVerb bmp
  !insertmacro RemoveVerb png
  !insertmacro RemoveVerb gif
  !insertmacro RemoveVerb tif
  !insertmacro RemoveVerb tiff
  !insertmacro RemoveVerb ico
  !endif
  DeleteRegKey HKCU "${KEY}"
  !ifdef DESKTOP_BUILD
    skipUnregister:
  !endif
  Delete "$INSTDIR\Uninstall.exe"
SectionEnd

; Never descend into a junction or remove a link to a relocated user folder.
Function un.RemoveLocalTree
  Exch $0
  Push $1
  Push $2
  Push $3
  StrLen $3 $0
  IntCmp $3 255 finish 0 finish
  System::Call 'kernel32::GetFileAttributesW(w r0) i.r3'
  IntOp $3 $3 & 0x400
  StrCmp $3 0 0 finish
  FindFirst $1 $2 "$0\*"
next:
  StrCmp $2 "" close
  StrCmp $2 "." advance
  StrCmp $2 ".." advance
  StrLen $3 $2
  IntCmp $3 255 advance 0 advance
  StrCpy $3 "$0\$2"
  System::Call 'kernel32::GetFileAttributesW(w r3) i.r3'
  IntOp $3 $3 & 0x410
  StrCmp $3 0 regular
  StrCmp $3 16 directory advance
regular:
  Delete "$0\$2"
  Goto advance
directory:
  Push "$0\$2"
  Call un.RemoveLocalTree
advance:
  FindNext $1 $2
  Goto next
close:
  FindClose $1
  RMDir "$0"
finish:
  Pop $3
  Pop $2
  Pop $1
  Pop $0
FunctionEnd

!macro RemoveEmptyLocal name
  System::Call 'kernel32::GetFileAttributesW(w "$INSTDIR\env\${name}") i.r0'
  IntOp $0 $0 & 0x410
  IntCmp $0 16 0 +2 +2
    RMDir "$INSTDIR\env\${name}"
!macroend

Section /o "un.删除设置、截图历史、自动保存的图片和贴图数据" userData
  Push "$INSTDIR\env\data"
  Call un.RemoveLocalTree
SectionEnd
Section /o "un.删除临时文件和未导出的录屏片段" userTemp
  Push "$INSTDIR\env\temp"
  Call un.RemoveLocalTree
SectionEnd
Section "un.-空目录"
  !insertmacro RemoveEmptyLocal temp
  !insertmacro RemoveEmptyLocal data
  RMDir "$INSTDIR\env"
  RMDir "$INSTDIR"
SectionEnd

Function un.onInit
  !insertmacro GuardSetup
  IfFileExists "$INSTDIR\.flypin-install.lock" incomplete
  IfFileExists "$INSTDIR\.flypin-install\building" incomplete
  IfFileExists "$INSTDIR\.flypin-install\done" incomplete
  IfFileExists "$INSTDIR\.flypin-install\pending" incomplete ready
incomplete:
  SetErrorLevel 1
  MessageBox MB_OK "请先完成安装或重新运行上次安装包，再卸载 FlyPin。" /SD IDOK
  Abort
ready:
  !ifdef DESKTOP_BUILD
    !insertmacro ReadInstallMode
    StrCmp $InstallMode "isolated" skipRegistrationCheck
  !endif
  ReadRegStr $0 HKCU "${KEY}" "InstallLocation"
  StrCmp $0 "$INSTDIR" +2
    Abort
  !ifdef DESKTOP_BUILD
    skipRegistrationCheck:
  !endif
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/DELDATA" $1
  ${IfNot} ${Errors}
    !insertmacro SelectSection ${userData}
  ${EndIf}
  ClearErrors
  ${GetOptions} $0 "/DELCACHE" $1
  ${IfNot} ${Errors}
    !insertmacro SelectSection ${userTemp}
  ${EndIf}
FunctionEnd
