Unicode true
RequestExecutionLevel user
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\FlyPin"
Name "FlyPin"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\FlyPin"
InstallDirRegKey HKCU "${KEY}" "InstallLocation"
Icon "..\assets\flypin.ico"
UninstallIcon "..\assets\flypin.ico"
SetCompressor /FINAL zlib
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "FlyPin"
VIAddVersionKey "FileDescription" "FlyPin 安装程序"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "RoamerFly"

!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_COMPONENTS
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

Function .onInit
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

Section "FlyPin"
  SetShellVarContext current
  SetOutPath "$INSTDIR"
  SetOverwrite on
  ClearErrors
  File /r "${PAYLOAD}\*"
  IfErrors 0 +3
    MessageBox MB_OK "文件无法写入，请退出 FlyPin 并检查目录权限。" /SD IDOK
    Abort
  CreateDirectory "$INSTDIR\env\data"
  CreateDirectory "$INSTDIR\env\temp"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "${KEY}" "DisplayName" "FlyPin"
  WriteRegStr HKCU "${KEY}" "Publisher" "RoamerFly"
  WriteRegStr HKCU "${KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${KEY}" "DisplayIcon" "$INSTDIR\FlyPin.exe"
  WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  CreateShortcut "$SMPROGRAMS\FlyPin.lnk" "$INSTDIR\FlyPin.exe"
  CreateShortcut "$DESKTOP\FlyPin.lnk" "$INSTDIR\FlyPin.exe"
SectionEnd

!macro RemoveVerb ext
  ReadRegStr $0 HKCU "Software\Classes\SystemFileAssociations\.${ext}\shell\FlyPin.PinImage" "Icon"
  StrCmp $0 '"$INSTDIR\FlyPin.exe",0' 0 +2
    DeleteRegKey HKCU "Software\Classes\SystemFileAssociations\.${ext}\shell\FlyPin.PinImage"
!macroend

Section "un.FlyPin 与运行组件"
  SectionIn RO
  SetShellVarContext current
  ClearErrors
  Delete "$INSTDIR\FlyPin.exe"
  IfErrors 0 +3
    MessageBox MB_OK "请退出 FlyPin 后再卸载。" /SD IDOK
    Abort
  !include "${CLEANUP}"
  Delete "$SMPROGRAMS\FlyPin.lnk"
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
  DeleteRegKey HKCU "${KEY}"
  Delete "$INSTDIR\Uninstall.exe"
SectionEnd

Section /o "un.删除设置、截图历史、自动保存的图片和贴图数据" userData
  RMDir /r "$INSTDIR\env\data"
SectionEnd
Section /o "un.删除临时文件和未导出的录屏片段" userTemp
  RMDir /r "$INSTDIR\env\temp"
SectionEnd
Section "un.-空目录"
  RMDir "$INSTDIR\env\temp"
  RMDir "$INSTDIR\env\data"
  RMDir "$INSTDIR\env"
  RMDir "$INSTDIR"
SectionEnd

Function un.onInit
  ReadRegStr $0 HKCU "${KEY}" "InstallLocation"
  StrCmp $0 "$INSTDIR" +2
    Abort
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
