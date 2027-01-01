!ifndef FLYPIN_DESKTOP_LINKS_INCLUDED
!define FLYPIN_DESKTOP_LINKS_INCLUDED
!include "Win\COM.nsh"

; Keep the development and 1.0.1 shortcuts separate. An upgrade leaves
; existing shell links (including a user's custom arguments) untouched.
!macro CreateDesktopLink path
  System::Call 'kernel32::GetFileAttributesW(w "${path}") i.r4 ?e'
  Pop $5
  ${If} $4 = -1
  ${AndIf} $5 = 2
    CreateShortcut "${path}" "$INSTDIR\FlyPin.exe" "" "$INSTDIR\FlyPin.exe" 0
  ${EndIf}
!macroend

; Read the stored target without resolving or launching it. A read error,
; custom command line, different target or reparse point preserves the file.
!macro RemoveDesktopLink path
  System::Call 'kernel32::GetFileAttributesW(w "${path}") i.r4'
  IntOp $4 $4 & 0x410
  ${If} $4 = 0
    StrCpy $0 0
    !insertmacro ComHlpr_CreateInProcInstance ${CLSID_ShellLink} ${IID_IShellLink} r0 ""
    ${If} $0 P<> 0
      StrCpy $1 0
      ${IUnknown::QueryInterface} $0 '("${IID_IPersistFile}",.r1)'
      ${If} $1 P<> 0
        ${IPersistFile::Load} $1 '("${path}",0).r2'
        ${IUnknown::Release} $1 ""
        ${If} $2 = 0
          ${IShellLink::GetPath} $0 '(.r3,${NSIS_MAX_STRLEN},0,4).r2'
          ${If} $2 = 0
          ${AndIf} $3 == "$INSTDIR\FlyPin.exe"
            ${IShellLink::GetArguments} $0 '(.r4,${NSIS_MAX_STRLEN}).r2'
            ${If} $2 = 0
            ${AndIf} $4 == ""
              Delete "${path}"
            ${EndIf}
          ${EndIf}
        ${EndIf}
      ${EndIf}
      ${IUnknown::Release} $0 ""
    ${EndIf}
  ${EndIf}
!macroend
!endif
