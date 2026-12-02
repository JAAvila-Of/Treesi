Unicode true
RequestExecutionLevel user
ManifestSupportedOS all
SetCompressor zlib
SetDatablockOptimize on
Name "Treesi Preview"
BrandingText "Treesi"
ShowInstDetails show
ShowUninstDetails show
!include "MUI2.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"
!include "Sections.nsh"
!include "payload.nsh"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\TreesiPreview"
!define FOLDER_MENU_KEY "Software\Classes\Directory\shell\Treesi"
!define BACKGROUND_MENU_KEY "Software\Classes\Directory\Background\shell\Treesi"
!define MENU_COMMAND '"$INSTDIR\Treesi.Desktop.exe" "%V"'
!define MENU_ICON '"$INSTDIR\Treesi.Desktop.exe",0'
!define PATH_NOTICE 'The treesi command could not be added to your user PATH. You can add "$INSTDIR\bin" manually.'
!define MUI_ICON "treesi.ico"
!define MUI_UNICON "treesi.ico"
!define MUI_WELCOMEPAGE_TEXT "Review local Git changes with Treesi.$\r$\n$\r$\nThis experimental build installs for your Windows account, adds a Start menu shortcut and, optionally, the treesi command and an Explorer menu entry. Git must already be available on PATH.$\r$\n$\r$\nClose Treesi before uninstalling. Your repositories and saved preferences are kept."
!define PATH_READY_NOTE " Open a new terminal to use the treesi command."
; Empty unless setup added the PATH entry, so the finish page never promises a command that is not there.
Var PathNote
!define MUI_FINISHPAGE_TEXT "Treesi Preview is installed. Open Treesi Preview from the Start menu.$PathNote$\r$\n$\r$\nGit is a separate requirement. This experimental installer has no OS publisher signature."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Function CheckInstallTarget
  System::Call 'kernel32::GetFileAttributesW(w "$SMPROGRAMS\Treesi Preview.lnk") i.r0'
  ${If} $0 != -1
    MessageBox MB_OK|MB_ICONSTOP "The Treesi Preview Start menu shortcut already exists. Remove or rename it before installing." /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
  System::Call 'kernel32::GetFileAttributesW(w "$LOCALAPPDATA\Programs") i.r0'
  ${If} $0 != -1
    IntOp $0 $0 & 0x400
    ${If} $0 != 0
      MessageBox MB_OK|MB_ICONSTOP "The installation parent is a link. Use a portable candidate in a regular directory." /SD IDOK
      SetErrorLevel 2
      Quit
    ${EndIf}
  ${EndIf}
  System::Call 'kernel32::GetFileAttributesW(w "$INSTDIR") i.r0'
  ${If} $0 != -1
    MessageBox MB_OK|MB_ICONSTOP "The Treesi Preview folder already exists. Uninstall the previous candidate or use a portable build in a separate directory." /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
  ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
  ${If} $0 != ""
    MessageBox MB_OK|MB_ICONSTOP "A Treesi Preview installation is already registered. Uninstall it before installing another candidate." /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
FunctionEnd

Section "Treesi Preview" SecCore
  SectionIn RO
  Call CheckInstallTarget
  CreateDirectory "$LOCALAPPDATA\Programs"
  System::Call 'kernel32::CreateDirectoryW(w "$INSTDIR", p 0) i.r0'
  ${If} $0 == 0
    MessageBox MB_OK|MB_ICONSTOP "The installation directory could not be created. No existing installation will be overwritten." /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
  ClearErrors
  WriteINIStr "$INSTDIR\installation.ini" "Identity" "Product" "TreesiPreview"
  WriteINIStr "$INSTDIR\installation.ini" "Identity" "Commit" "${SOURCE_COMMIT}"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  ${If} ${Errors}
    MessageBox MB_OK|MB_ICONSTOP "Installation metadata could not be written. No previous installation was overwritten." /SD IDOK
    SetErrorLevel 3
    Quit
  ${EndIf}
  !insertmacro InstallPayload
  SetOutPath "$INSTDIR"
  CreateShortcut "$SMPROGRAMS\Treesi Preview.lnk" "$INSTDIR\Treesi.Desktop.exe" "" "$INSTDIR\Treesi.Desktop.exe" 0 SW_SHOWNORMAL
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "Treesi Preview"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${PRODUCT_VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "Treesi contributors"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\Treesi.Desktop.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '$\"$INSTDIR\Uninstall.exe$\" /S'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "TreesiPathEntry" 0
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "TreesiExplorerMenu" 0
SectionEnd

Section "Add treesi command and Explorer menu" SecIntegration
  SetOutPath "$INSTDIR\bin"
  File "bin\treesi.cmd"
  File "bin\treesi"
  SetOutPath "$INSTDIR"
  ; The bundled helper edits the raw user PATH; NSIS never handles its string, so there is no length limit.
  StrCpy $1 0
  nsExec::ExecToLog '"$INSTDIR\Treesi.Integration.exe" path add'
  Pop $0
  ${If} $0 S== "0"
    StrCpy $1 1
    StrCpy $PathNote "${PATH_READY_NOTE}"
  ${ElseIf} $0 S!= "2"
    DetailPrint '${PATH_NOTICE}'
    ${IfNot} ${Silent}
      MessageBox MB_OK|MB_ICONINFORMATION '${PATH_NOTICE}' /SD IDOK
    ${EndIf}
  ${EndIf}
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "TreesiPathEntry" $1
  ; An existing menu key belongs to someone else: write neither key unless both are absent.
  StrCpy $1 0
  System::Call 'advapi32::RegOpenKeyExW(p 0x80000001, w "${FOLDER_MENU_KEY}", i 0, i 0x20119, *p .r3) i.r0'
  ${If} $0 = 0
    System::Call 'advapi32::RegCloseKey(p r3)'
  ${EndIf}
  System::Call 'advapi32::RegOpenKeyExW(p 0x80000001, w "${BACKGROUND_MENU_KEY}", i 0, i 0x20119, *p .r3) i.r2'
  ${If} $2 = 0
    System::Call 'advapi32::RegCloseKey(p r3)'
  ${EndIf}
  ${If} $0 = 2
  ${AndIf} $2 = 2
    WriteRegStr HKCU "${FOLDER_MENU_KEY}" "" "Open with Treesi"
    WriteRegStr HKCU "${FOLDER_MENU_KEY}" "Icon" '${MENU_ICON}'
    WriteRegStr HKCU "${FOLDER_MENU_KEY}\command" "" '${MENU_COMMAND}'
    WriteRegStr HKCU "${BACKGROUND_MENU_KEY}" "" "Open with Treesi"
    WriteRegStr HKCU "${BACKGROUND_MENU_KEY}" "Icon" '${MENU_ICON}'
    WriteRegStr HKCU "${BACKGROUND_MENU_KEY}\command" "" '${MENU_COMMAND}'
    StrCpy $1 1
  ${EndIf}
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "TreesiExplorerMenu" $1
  ${If} $1 = 1
    System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
  ${EndIf}
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecIntegration} "Adds the treesi command to your user PATH and Open with Treesi to File Explorer folder menus. Other accounts are not changed."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Function .onInit
  SetShellVarContext current
  SetRegView 64
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\Treesi Preview"
  ${IfNot} ${IsNativeAMD64}
    MessageBox MB_OK|MB_ICONSTOP "This candidate requires Windows x64." /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
  Call CheckInstallTarget
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/NOINTEGRATION" $1
  ${IfNot} ${Errors}
    !insertmacro UnselectSection ${SecIntegration}
  ${EndIf}
FunctionEnd

Function un.onInit
  SetShellVarContext current
  SetRegView 64
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\Treesi Preview"
  System::Call 'kernel32::GetFileAttributesW(w "$LOCALAPPDATA\Programs") i.r0'
  ${If} $0 != -1
    IntOp $0 $0 & 0x400
    ${If} $0 != 0
      MessageBox MB_OK|MB_ICONSTOP "The installation parent is a link. Nothing was removed." /SD IDOK
      SetErrorLevel 2
      Quit
    ${EndIf}
  ${EndIf}
  !insertmacro CheckOwnedDirectories
  System::Call 'kernel32::GetFileAttributesW(w "$INSTDIR\bin") i.r0'
  ${If} $0 != -1
    IntOp $0 $0 & 0x400
    ${If} $0 != 0
      MessageBox MB_OK|MB_ICONSTOP "The installation bin folder is a link. Nothing was removed." /SD IDOK
      SetErrorLevel 2
      Quit
    ${EndIf}
  ${EndIf}
  ReadINIStr $0 "$INSTDIR\installation.ini" "Identity" "Product"
  ReadINIStr $1 "$INSTDIR\installation.ini" "Identity" "Commit"
  ${If} $0 != "TreesiPreview"
  ${OrIf} $1 != "${SOURCE_COMMIT}"
    MessageBox MB_OK|MB_ICONSTOP "This installation does not match this uninstaller. Nothing was removed." /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
  !insertmacro CheckPayloadNotInUse
FunctionEnd

Section "Uninstall"
  !insertmacro CheckOwnedDirectories
  ReadRegDWORD $1 HKCU "${UNINSTALL_KEY}" "TreesiPathEntry"
  ReadRegDWORD $2 HKCU "${UNINSTALL_KEY}" "TreesiExplorerMenu"
  ${If} $1 = 1
    nsExec::ExecToLog '"$INSTDIR\Treesi.Integration.exe" path remove'
    Pop $0
    ${If} $0 S!= "0"
    ${AndIf} $0 S!= "2"
      DetailPrint 'Remove "$INSTDIR\bin" from your user PATH manually.'
    ${EndIf}
  ${EndIf}
  ${If} $2 = 1
    ; Keep a menu key that no longer runs this installation's command.
    StrCpy $3 '${MENU_COMMAND}'
    ReadRegStr $0 HKCU "${FOLDER_MENU_KEY}\command" ""
    ${If} $0 S== $3
      DeleteRegKey HKCU "${FOLDER_MENU_KEY}"
    ${EndIf}
    ReadRegStr $0 HKCU "${BACKGROUND_MENU_KEY}\command" ""
    ${If} $0 S== $3
      DeleteRegKey HKCU "${BACKGROUND_MENU_KEY}"
    ${EndIf}
    System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
  ${EndIf}
  Delete "$INSTDIR\bin\treesi.cmd"
  Delete "$INSTDIR\bin\treesi"
  RMDir "$INSTDIR\bin"
  !insertmacro RemovePayload
  Delete "$INSTDIR\installation.ini"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\Treesi Preview.lnk"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
SectionEnd
