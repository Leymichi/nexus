; NEXUS Browser installer for Windows 10 and 11, x64.
; Built by installer/build.sh, which passes VERSION and OUTFILE
; and generates files.nsh with the exact list of files to install and remove.
Unicode true
ManifestDPIAware true
ManifestSupportedOS Win10
SetCompressor /SOLID lzma
RequestExecutionLevel user ; Installs for the current user, so neither it nor an update needs an administrator.

!include MUI2.nsh
!include x64.nsh
!include WinVer.nsh
!include LogicLib.nsh
!include FileFunc.nsh
!include Win\COM.nsh
!include Win\Propkey.nsh
!include files.nsh

!define NAME "NEXUS Browser"
!define APPID "NEXUS.Browser"
!define EXE "NEXUS.exe"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${NAME}"
!define CLIENT_KEY "Software\Clients\StartMenuInternet\${NAME}"
!define DATA "$LOCALAPPDATA\NEXUS\Browser"
!define WEBVIEW_CLIENT "Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"

Name "${NAME}"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\${NAME}"
InstallDirRegKey HKCU "${UNINSTALL_KEY}" "InstallLocation"
BrandingText "${NAME} ${VERSION}"
VIProductVersion "${VERSION}.0"

!define MUI_ICON "..\src\Nexus.Browser\Assets\nexus.ico"
!define MUI_UNICON "..\src\Nexus.Browser\Assets\nexus.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Ukrainian"
!insertmacro MUI_LANGUAGE "English"

VIAddVersionKey /LANG=${LANG_UKRAINIAN} "ProductName" "${NAME}"
VIAddVersionKey /LANG=${LANG_UKRAINIAN} "FileDescription" "Інсталятор ${NAME}"
VIAddVersionKey /LANG=${LANG_UKRAINIAN} "CompanyName" "NEXUS"
VIAddVersionKey /LANG=${LANG_UKRAINIAN} "LegalCopyright" "NEXUS"
VIAddVersionKey /LANG=${LANG_UKRAINIAN} "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=${LANG_UKRAINIAN} "ProductVersion" "${VERSION}"

LangString NeedWindows ${LANG_UKRAINIAN} "${NAME} працює лише на 64-розрядних Windows 10 (версія 1809 або новіша) та Windows 11."
LangString NeedWindows ${LANG_ENGLISH} "${NAME} needs 64-bit Windows 10 (version 1809 or later) or Windows 11."
LangString StillRunning ${LANG_UKRAINIAN} "${NAME} ще працює. Закрийте браузер і натисніть «Повторити»."
LangString StillRunning ${LANG_ENGLISH} "${NAME} is still running. Close the browser and press Retry."
LangString WebViewStep ${LANG_UKRAINIAN} "Встановлення Microsoft Edge WebView2 Runtime (потрібен інтернет)..."
LangString WebViewStep ${LANG_ENGLISH} "Installing Microsoft Edge WebView2 Runtime (needs internet access)..."
LangString WebViewFound ${LANG_UKRAINIAN} "Microsoft Edge WebView2 Runtime уже встановлено: версія $0"
LangString WebViewFound ${LANG_ENGLISH} "Microsoft Edge WebView2 Runtime is already installed: version $0"
LangString WebViewFailed ${LANG_UKRAINIAN} "Не вдалося встановити Microsoft Edge WebView2 Runtime. ${NAME} встановлено, але сторінки не відкриються, доки цього компонента немає. Перевірте інтернет: браузер запропонує встановити його під час запуску."
LangString WebViewFailed ${LANG_ENGLISH} "Microsoft Edge WebView2 Runtime could not be installed. ${NAME} is installed, but pages will not open without it. Check the internet connection: the browser will offer to install it."
LangString RemoveData ${LANG_UKRAINIAN} "Видалити також профіль: закладки, історію, паролі та налаштування?$\r$\n$\r$\nЯкщо відповісти «Ні», вони залишаться для наступного встановлення."
LangString RemoveData ${LANG_ENGLISH} "Also delete your profile: bookmarks, history, passwords and settings?$\r$\n$\r$\nChoose No to keep them for the next installation."
LangString Description ${LANG_UKRAINIAN} "Швидкий браузер для Windows"
LangString Description ${LANG_ENGLISH} "A fast browser for Windows"

; Asks a running browser to save its tabs and close. Uses the installed copy, so it also works during an update.
!macro CLOSE_BROWSER
  ${If} ${FileExists} "$INSTDIR\${EXE}"
    ${Do}
      ExecWait '"$INSTDIR\${EXE}" --quit' $1
      ${If} $1 = 0
        ${ExitDo}
      ${EndIf}
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$(StillRunning)" /SD IDCANCEL IDRETRY +3
      SetErrorLevel 2
      Quit
    ${Loop}
  ${EndIf}
!macroend

; The application id ties the shortcut to the taskbar button and to notifications.
!macro SHORTCUT path
  CreateShortcut "${path}" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0 SW_SHOWNORMAL "" "$(Description)"
  !insertmacro ComHlpr_CreateInProcInstance ${CLSID_ShellLink} ${IID_IShellLink} r0 ""
  ${If} $0 P<> 0
    ${IUnknown::QueryInterface} $0 '("${IID_IPersistFile}",.r1)'
    ${If} $1 P<> 0
      ${IPersistFile::Load} $1 '("${path}", ${STGM_READWRITE})'
      ${IUnknown::QueryInterface} $0 '("${IID_IPropertyStore}",.r2)'
      ${If} $2 P<> 0
        System::Call '*${SYSSTRUCT_PROPERTYKEY}(${PKEY_AppUserModel_ID})p.r3'
        System::Call '*(&w${NSIS_MAX_STRLEN} "${APPID}")p.r5'
        System::Call '*${SYSSTRUCT_PROPVARIANT}(${VT_LPWSTR},,p r5)p.r4'
        ${IPropertyStore::SetValue} $2 '($3,$4)'
        ${IPropertyStore::Commit} $2 ""
        System::Free $5
        System::Free $4
        System::Free $3
        ${IUnknown::Release} $2 ""
      ${EndIf}
      ${IPersistFile::Save} $1 '("${path}",1)'
      ${IUnknown::Release} $1 ""
    ${EndIf}
    ${IUnknown::Release} $0 ""
  ${EndIf}
!macroend

; $0 = installed WebView2 version, empty if there is none.
Function FindWebView
  ReadRegStr $0 HKLM "SOFTWARE\WOW6432Node\${WEBVIEW_CLIENT}" "pv"
  ${If} $0 == ""
  ${OrIf} $0 == "0.0.0.0"
    ReadRegStr $0 HKCU "Software\${WEBVIEW_CLIENT}" "pv"
  ${EndIf}
  ${If} $0 == "0.0.0.0"
    StrCpy $0 ""
  ${EndIf}
FunctionEnd

Function .onInit
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
  ${OrIfNot} ${AtLeastBuild} 17763
    MessageBox MB_OK|MB_ICONSTOP "$(NeedWindows)" /SD IDOK
    SetErrorLevel 3
    Quit
  ${EndIf}
FunctionEnd

Section
  Var /GLOBAL IsUpdate
  StrCpy $IsUpdate 0
  ReadRegStr $2 HKCU "${UNINSTALL_KEY}" "DisplayVersion"
  ${If} $2 != ""
    StrCpy $IsUpdate 1
  ${EndIf}

  !insertmacro CLOSE_BROWSER

  ${If} $IsUpdate = 1
    ; The profile is outside the program folder and is not touched. A copy is made anyway,
    ; so that a newer version that misreads an old file cannot lose it.
    CreateDirectory "${DATA}\Backup"
    CopyFiles /SILENT "${DATA}\Profile\*.json" "${DATA}\Backup"
    CopyFiles /SILENT "${DATA}\Profile\*.jsonl" "${DATA}\Backup"
    ; The old version removes exactly the files it installed.
    ${If} ${FileExists} "$INSTDIR\Uninstall.exe"
      ExecWait '"$INSTDIR\Uninstall.exe" /S /UPDATE _?=$INSTDIR'
    ${EndIf}
    ClearErrors
  ${EndIf}

  !insertmacro INSTALL_FILES
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; WebView2 Runtime: part of Windows 11, sometimes missing on Windows 10.
  Call FindWebView
  ${If} $0 == ""
    DetailPrint "$(WebViewStep)"
    ${If} ${FileExists} "$INSTDIR\MicrosoftEdgeWebview2Setup.exe"
      ExecWait '"$INSTDIR\MicrosoftEdgeWebview2Setup.exe" /silent /install' $1
    ${EndIf}
    Call FindWebView
    ${If} $0 == ""
      MessageBox MB_OK|MB_ICONEXCLAMATION "$(WebViewFailed)" /SD IDOK
    ${EndIf}
  ${Else}
    DetailPrint "$(WebViewFound)"
  ${EndIf}

  !insertmacro SHORTCUT "$SMPROGRAMS\${NAME}.lnk"
  ; An update does not bring back a desktop shortcut that the user has deleted.
  ${If} $IsUpdate = 0
  ${OrIf} ${FileExists} "$DESKTOP\${NAME}.lnk"
    !insertmacro SHORTCUT "$DESKTOP\${NAME}.lnk"
  ${EndIf}

  ; Notifications
  WriteRegStr HKCU "Software\Classes\AppUserModelId\${APPID}" "DisplayName" "${NAME}"
  WriteRegStr HKCU "Software\Classes\AppUserModelId\${APPID}" "IconUri" "$INSTDIR\nexus.png"

  ; Lets the user choose NEXUS as the default browser in Windows Settings
  WriteRegStr HKCU "Software\Classes\NexusHTML" "" "${NAME} HTML"
  WriteRegStr HKCU "Software\Classes\NexusHTML\DefaultIcon" "" "$INSTDIR\${EXE},0"
  WriteRegStr HKCU "Software\Classes\NexusHTML\shell\open\command" "" '"$INSTDIR\${EXE}" "%1"'
  WriteRegStr HKCU "${CLIENT_KEY}" "" "${NAME}"
  WriteRegStr HKCU "${CLIENT_KEY}\DefaultIcon" "" "$INSTDIR\${EXE},0"
  WriteRegStr HKCU "${CLIENT_KEY}\shell\open\command" "" '"$INSTDIR\${EXE}"'
  WriteRegStr HKCU "${CLIENT_KEY}\Capabilities" "ApplicationName" "${NAME}"
  WriteRegStr HKCU "${CLIENT_KEY}\Capabilities" "ApplicationIcon" "$INSTDIR\${EXE},0"
  WriteRegStr HKCU "${CLIENT_KEY}\Capabilities" "ApplicationDescription" "$(Description)"
  WriteRegStr HKCU "${CLIENT_KEY}\Capabilities\StartMenu" "StartMenuInternet" "${NAME}"
  WriteRegStr HKCU "${CLIENT_KEY}\Capabilities\URLAssociations" "http" "NexusHTML"
  WriteRegStr HKCU "${CLIENT_KEY}\Capabilities\URLAssociations" "https" "NexusHTML"
  WriteRegStr HKCU "${CLIENT_KEY}\Capabilities\FileAssociations" ".html" "NexusHTML"
  WriteRegStr HKCU "${CLIENT_KEY}\Capabilities\FileAssociations" ".htm" "NexusHTML"
  WriteRegStr HKCU "${CLIENT_KEY}\Capabilities\FileAssociations" ".pdf" "NexusHTML"
  WriteRegStr HKCU "Software\RegisteredApplications" "${NAME}" "${CLIENT_KEY}\Capabilities"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\App Paths\${EXE}" "" "$INSTDIR\${EXE}"

  ; "Installed apps" in Windows Settings
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "${NAME}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "NEXUS"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${EXE},0"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" "$0"

  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)' ; SHCNE_ASSOCCHANGED
SectionEnd

Section "Uninstall"
  !insertmacro CLOSE_BROWSER

  !insertmacro REMOVE_FILES
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"

  ; During an update the shortcuts and registration stay, and so do pinned taskbar buttons.
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/UPDATE" $1
  ${IfNot} ${Errors}
    Return
  ${EndIf}

  Delete "$SMPROGRAMS\${NAME}.lnk"
  Delete "$DESKTOP\${NAME}.lnk"
  DeleteRegKey HKCU "Software\Classes\AppUserModelId\${APPID}"
  DeleteRegKey HKCU "Software\Classes\NexusHTML"
  DeleteRegKey HKCU "${CLIENT_KEY}"
  DeleteRegValue HKCU "Software\RegisteredApplications" "${NAME}"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\App Paths\${EXE}"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'

  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 "$(RemoveData)" /SD IDNO IDNO keep
    RMDir /r "${DATA}"
    RMDir "$LOCALAPPDATA\NEXUS"
  keep:
SectionEnd
