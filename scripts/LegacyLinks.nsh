!ifndef FLYPIN_LEGACY_LINKS_INCLUDED
!define FLYPIN_LEGACY_LINKS_INCLUDED

; The 1.0.1 image verbs had no Owner field. Before a deletion, require
; exactly the original values and subkeys, including the command key.
!macro LegacyLinkShape path values children result
  StrCpy ${result} 0
  System::Call 'advapi32::RegOpenKeyExW(p 0x80000001, w "${path}", i 0, i 0x20019, *p .r0) i.r1'
  ${If} $1 = 0
    System::Call 'advapi32::RegQueryInfoKeyW(p r0, p 0, p 0, p 0, *i .r1, p 0, p 0, *i .r2, p 0, p 0, p 0, p 0) i.r7'
    System::Call 'advapi32::RegCloseKey(p r0)'
    ${If} $7 = 0
    ${AndIf} $1 = ${children}
    ${AndIf} $2 = ${values}
      StrCpy ${result} 1
    ${EndIf}
  ${EndIf}
!macroend

!macro RemoveLegacyPinImage extension
  !define _FLYPIN_PIN_VERB "Software\Classes\SystemFileAssociations\.${extension}\shell\FlyPin.PinImage"
  !insertmacro LegacyLinkShape "${_FLYPIN_PIN_VERB}" 3 1 $3
  !insertmacro LegacyLinkShape "${_FLYPIN_PIN_VERB}\command" 1 0 $4
  ${If} $3 = 1
  ${AndIf} $4 = 1
    !insertmacro DesktopTextMatches "${_FLYPIN_PIN_VERB}" "" "用 FlyPin 置顶图片" $3
    !insertmacro DesktopTextMatches "${_FLYPIN_PIN_VERB}" "Icon" '"$INSTDIR\FlyPin.exe",0' $4
    !insertmacro DesktopTextMatches "${_FLYPIN_PIN_VERB}" "MultiSelectModel" "Single" $5
    !insertmacro DesktopTextMatches "${_FLYPIN_PIN_VERB}\command" "" '"$INSTDIR\FlyPin.exe" --pin-file "%1"' $6
    ${If} $3 = 1
    ${AndIf} $4 = 1
    ${AndIf} $5 = 1
    ${AndIf} $6 = 1
      DeleteRegValue HKCU "${_FLYPIN_PIN_VERB}\command" ""
      DeleteRegKey /ifempty HKCU "${_FLYPIN_PIN_VERB}\command"
      DeleteRegValue HKCU "${_FLYPIN_PIN_VERB}" "MultiSelectModel"
      DeleteRegValue HKCU "${_FLYPIN_PIN_VERB}" "Icon"
      DeleteRegValue HKCU "${_FLYPIN_PIN_VERB}" ""
      DeleteRegKey /ifempty HKCU "${_FLYPIN_PIN_VERB}"
    ${EndIf}
  ${EndIf}
  !undef _FLYPIN_PIN_VERB
!macroend

!macro RemoveLegacyLinks
  !ifdef CLASSIC_IDENTITY
    ${If} $InstallMode == "registered"
      !insertmacro DesktopTextMatches "Software\Microsoft\Windows\CurrentVersion\Run" "FlyPin" '"$INSTDIR\FlyPin.exe" --tray' $3
      ${If} $3 = 1
        DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "FlyPin"
      ${EndIf}
      !insertmacro RemoveLegacyPinImage jpg
      !insertmacro RemoveLegacyPinImage jpeg
      !insertmacro RemoveLegacyPinImage bmp
      !insertmacro RemoveLegacyPinImage png
      !insertmacro RemoveLegacyPinImage gif
      !insertmacro RemoveLegacyPinImage tif
      !insertmacro RemoveLegacyPinImage tiff
      !insertmacro RemoveLegacyPinImage ico
    ${EndIf}
  !endif
!macroend

!endif
