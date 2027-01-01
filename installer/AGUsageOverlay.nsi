; AG Usage Overlay — Per-user NSIS 3 Installer (Spanish)
Unicode true

!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"

!define APP_NAME        "AG Usage Overlay"
!define APP_EXE         "AGUsageOverlay.exe"
!ifndef APP_VERSION
!define APP_VERSION     "1.5.0"
!endif
!define APP_PUBLISHER   "AG Usage Overlay"
!define APP_DESC        "Overlay de uso semanal de Google Antigravity"
!define UNINST_KEY      "Software\Microsoft\Windows\CurrentVersion\Uninstall\AGUsageOverlay"
!define RUN_KEY         "Software\Microsoft\Windows\CurrentVersion\Run"
!define RUN_VALUE_NAME  "AGUsageOverlay"
!define SM_FOLDER       "AG Usage Overlay"

Name "${APP_NAME} ${APP_VERSION}"
OutFile "..\dist\AGUsageOverlay_Setup_${APP_VERSION}.exe"
InstallDir "$LOCALAPPDATA\Programs\AGUsageOverlay"
InstallDirRegKey HKCU "${UNINST_KEY}" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma
ShowInstDetails nevershow
ShowUninstDetails nevershow

; Version metadata
VIProductVersion "${APP_VERSION}.0"
VIFileVersion    "${APP_VERSION}.0"
VIAddVersionKey /LANG=3082 "ProductName"      "${APP_NAME}"
VIAddVersionKey /LANG=3082 "ProductVersion"   "${APP_VERSION}"
VIAddVersionKey /LANG=3082 "FileVersion"      "${APP_VERSION}"
VIAddVersionKey /LANG=3082 "FileDescription"  "Instalador de ${APP_NAME}"
VIAddVersionKey /LANG=3082 "CompanyName"      "${APP_PUBLISHER}"
VIAddVersionKey /LANG=3082 "LegalCopyright"   "Copyright (c) 2026"

; Icons
!define MUI_ICON   "..\assets\app.ico"
!define MUI_UNICON "..\assets\app.ico"
!define MUI_ABORTWARNING

; Welcome & Finish customization
!define MUI_WELCOMEPAGE_TITLE "Bienvenido al instalador de ${APP_NAME}"
!define MUI_WELCOMEPAGE_TEXT "Este asistente instalará ${APP_NAME} ${APP_VERSION} en tu cuenta de usuario (no requiere permisos de administrador).$\r$\n$\r$\nMuestra tu cuota y tokens semanales de Google Antigravity y se alterna al instante con la tecla «+»."

!define MUI_COMPONENTSPAGE_SMALLDESC
!define MUI_FINISHPAGE_TITLE "Instalación completada"
!define MUI_FINISHPAGE_TEXT "${APP_NAME} se ha instalado correctamente en tu equipo."
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Iniciar ${APP_NAME} ahora"

; Installer pages
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

; Uninstaller pages
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

; Language
!insertmacro MUI_LANGUAGE "Spanish"

; Installer options
InstType "Estándar"

Section "Aplicación principal (obligatorio)" SecMain
  SectionIn RO

  ; Close any running instance cleanly before overwriting files
  nsExec::ExecToStack 'taskkill /IM ${APP_EXE} /F'
  Pop $0
  Pop $1
  Sleep 350

  SetOutPath "$INSTDIR"
  File "..\dist\${APP_EXE}"
  File "..\assets\app.ico"

  ; Start menu shortcuts
  CreateDirectory "$SMPROGRAMS\${SM_FOLDER}"
  CreateShortcut "$SMPROGRAMS\${SM_FOLDER}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\app.ico" 0
  CreateShortcut "$SMPROGRAMS\${SM_FOLDER}\Desinstalar ${APP_NAME}.lnk" "$INSTDIR\Uninstall.exe" "" "$INSTDIR\app.ico" 0

  ; Write uninstaller
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; Register in Apps & Features (HKCU)
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0

  WriteRegStr   HKCU "${UNINST_KEY}" "DisplayName"     "${APP_NAME}"
  WriteRegStr   HKCU "${UNINST_KEY}" "DisplayVersion"  "${APP_VERSION}"
  WriteRegStr   HKCU "${UNINST_KEY}" "Publisher"       "${APP_PUBLISHER}"
  WriteRegStr   HKCU "${UNINST_KEY}" "Comments"        "${APP_DESC}"
  WriteRegStr   HKCU "${UNINST_KEY}" "DisplayIcon"     "$INSTDIR\app.ico"
  WriteRegStr   HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr   HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr   HKCU "${UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify"        1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair"        1
  WriteRegDWORD HKCU "${UNINST_KEY}" "EstimatedSize"   $0
SectionEnd

Section "Iniciar con Windows" SecAutoStart
  SectionIn 1
  WriteRegStr HKCU "${RUN_KEY}" "${RUN_VALUE_NAME}" '"$INSTDIR\${APP_EXE}" --tray'
SectionEnd

Section /o "Acceso directo en el escritorio" SecDesktop
  SectionIn 1
  CreateShortcut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\app.ico" 0
SectionEnd

; Component descriptions (Spanish)
LangString DESC_SecMain ${LANG_SPANISH} "Instala ${APP_NAME} y los accesos directos en el menú Inicio."
LangString DESC_SecAutoStart ${LANG_SPANISH} "Arranca automáticamente en la bandeja del sistema al iniciar sesión en Windows."
LangString DESC_SecDesktop ${LANG_SPANISH} "Crea un acceso directo de ${APP_NAME} en el escritorio."

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain}      $(DESC_SecMain)
  !insertmacro MUI_DESCRIPTION_TEXT ${SecAutoStart} $(DESC_SecAutoStart)
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop}   $(DESC_SecDesktop)
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  ; Kill running instance before deleting files
  nsExec::ExecToStack 'taskkill /IM ${APP_EXE} /F'
  Pop $0
  Pop $1
  Sleep 350

  ; Remove autostart value
  DeleteRegValue HKCU "${RUN_KEY}" "${RUN_VALUE_NAME}"

  ; Remove shortcuts
  Delete "$DESKTOP\${APP_NAME}.lnk"
  Delete "$SMPROGRAMS\${SM_FOLDER}\${APP_NAME}.lnk"
  Delete "$SMPROGRAMS\${SM_FOLDER}\Desinstalar ${APP_NAME}.lnk"
  RMDir  "$SMPROGRAMS\${SM_FOLDER}"

  ; Remove files
  Delete "$INSTDIR\${APP_EXE}"
  Delete "$INSTDIR\app.ico"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir  "$INSTDIR"

  ; Remove uninstall registry entry
  DeleteRegKey HKCU "${UNINST_KEY}"
SectionEnd
