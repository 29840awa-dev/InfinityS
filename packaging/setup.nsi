Unicode true
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 32
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"
!include "WinVer.nsh"
!include "x64.nsh"
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\InfinityS"
!define MUI_ICON "${ICON}"
!define MUI_UNICON "${ICON}"
Name "InfinityS"
OutFile "${TARGET}"
InstallDir "$LOCALAPPDATA\Programs\InfinityS"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "InfinityS"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "InfinityS — Windows network profiles and proxy client"
VIAddVersionKey "LegalCopyright" "InfinityS Contributors; see LICENSE and NOTICE.md"
ShowInstDetails show
ShowUninstDetails show
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "English"
Var LocalOnly

!macro RequireClosed file
  ${If} ${FileExists} "$INSTDIR\${file}"
    ClearErrors
    FileOpen $0 "$INSTDIR\${file}" a
    ${If} ${Errors}
      MessageBox MB_ICONSTOP|MB_OK "请先从托盘完全退出 InfinityS，等待内核停止后再试。$\r$\nPlease exit InfinityS before continuing." /SD IDOK
      SetErrorLevel 32
      Quit
    ${EndIf}
    FileClose $0
  ${EndIf}
!macroend

!macro CheckSession
  SetShellVarContext current
  !insertmacro RequireClosed "v2rayN.exe"
  !insertmacro RequireClosed "TrafficGuard.exe"
  !insertmacro RequireClosed "AmazTool.exe"
  !insertmacro RequireClosed "bin\xray\xray.exe"
  !insertmacro RequireClosed "bin\sing_box\sing-box.exe"
  !insertmacro RequireClosed "bin\mihomo\mihomo.exe"
!macroend

Function .onInit
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
    MessageBox MB_ICONSTOP|MB_OK "Windows 10 / 11 x64 required." /SD IDOK
    SetErrorLevel 50
    Quit
  ${EndIf}
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/NOINTEGRATION" $R1
  ${IfNot} ${Errors}
    StrCpy $LocalOnly 1
  ${EndIf}
  ${IfNot} ${FileExists} "$INSTDIR\InfinityS.manifest.json"
    ${If} ${FileExists} "$INSTDIR\v2rayN.exe"
    ${OrIf} ${FileExists} "$INSTDIR\Uninstall.exe"
      MessageBox MB_ICONSTOP|MB_OK "请勿覆盖其他客户端。Choose a separate installation directory." /SD IDOK
      SetErrorLevel 80
      Quit
    ${EndIf}
  ${EndIf}
  !insertmacro CheckSession
FunctionEnd

Section "InfinityS"
  SetOverwrite on
  !include "${STAGE}\install.nsh"
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  ${If} $LocalOnly != 1
    CreateShortcut "$DESKTOP\InfinityS.lnk" "$INSTDIR\v2rayN.exe"
    CreateShortcut "$SMPROGRAMS\InfinityS.lnk" "$INSTDIR\v2rayN.exe"
    WriteRegStr HKCU "${KEY}" "DisplayName" "InfinityS"
    WriteRegStr HKCU "${KEY}" "Publisher" "InfinityS Contributors"
    WriteRegStr HKCU "${KEY}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKCU "${KEY}" "DisplayIcon" "$INSTDIR\v2rayN.exe"
    WriteRegStr HKCU "${KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegStr HKCU "${KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
    WriteRegDWORD HKCU "${KEY}" "NoModify" 1
    WriteRegDWORD HKCU "${KEY}" "NoRepair" 1
  ${EndIf}
SectionEnd

Function un.onInit
  ${IfNot} ${FileExists} "$INSTDIR\InfinityS.manifest.json"
    SetErrorLevel 2
    Quit
  ${EndIf}
  !insertmacro CheckSession
FunctionEnd

Section "Uninstall"
  !include "${STAGE}\uninstall.nsh"
  ReadRegStr $0 HKCU "${KEY}" "InstallLocation"
  ${If} $0 == $INSTDIR
    Delete "$DESKTOP\InfinityS.lnk"
    Delete "$SMPROGRAMS\InfinityS.lnk"
    DeleteRegKey HKCU "${KEY}"
  ${EndIf}
  Delete "$INSTDIR\Uninstall.exe"
  ; Never recursively delete the application directory: it may contain profiles and recovery data.
  RMDir "$INSTDIR"
SectionEnd
