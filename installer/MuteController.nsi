; Compilazione: makensis installer/MuteController.nsi  (dopo: dotnet build src -c Release -o out)
Unicode true
!include MUI2.nsh
!include LogicLib.nsh
!include Sections.nsh

!define NAME "Mute Controller"
!define VERSION "2.0.0"
!define EXE "MuteController.exe"
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\MuteController"
!define RUN_KEY "Software\Microsoft\Windows\CurrentVersion\Run"

Name "${NAME}"
OutFile "..\dist\MuteController-Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\MuteController"
RequestExecutionLevel user
SetCompressor /SOLID lzma
VIProductVersion "${VERSION}.0"
!define MUI_WELCOMEPAGE_TEXT "$(Welcome)"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
; La lingua segue quella di Windows; la prima è quella di riserva.
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "Italian"

!macro VersionInfo LANG DESCRIPTION
  VIAddVersionKey /LANG=${LANG} ProductName "${NAME}"
  VIAddVersionKey /LANG=${LANG} ProductVersion "${VERSION}"
  VIAddVersionKey /LANG=${LANG} FileVersion "${VERSION}"
  VIAddVersionKey /LANG=${LANG} FileDescription "${DESCRIPTION}"
  VIAddVersionKey /LANG=${LANG} LegalCopyright ""
!macroend
!insertmacro VersionInfo ${LANG_ENGLISH} "${NAME} Setup"
!insertmacro VersionInfo ${LANG_ITALIAN} "Installazione di ${NAME}"

LangString Welcome ${LANG_ENGLISH} "With your CMF Buds Pro 2 connected, the dial on the charging case switches the microphone on and off during calls: press it twice, or turn it one click and straight back.$\r$\n$\r$\nREQUIRED: in the Nothing X app on your phone, set the double press of the case dial during a call to mute/unmute microphone. Then close Nothing X: it may keep the earbuds busy."
LangString Welcome ${LANG_ITALIAN} "Con le CMF Buds Pro 2 connesse, la rotella del case attiva e disattiva il microfono durante le call: premila due volte, oppure girala di uno scatto e subito indietro.$\r$\n$\r$\nFONDAMENTALE: nell'app Nothing X sul telefono, imposta la doppia pressione della rotella in chiamata su attiva/disattiva microfono. Poi chiudi Nothing X: potrebbe tenere occupate le cuffie."
LangString StillRunning ${LANG_ENGLISH} "${NAME} is still running. Close it from the icon next to the clock and try again."
LangString StillRunning ${LANG_ITALIAN} "${NAME} è ancora in esecuzione. Chiudilo dall'icona vicino all'orologio e riprova."
LangString NeedsNet ${LANG_ENGLISH} "This app needs .NET Framework 4.8 (included in Windows 11 and in an up-to-date Windows 10). Update Windows and try again."
LangString NeedsNet ${LANG_ITALIAN} "Serve .NET Framework 4.8 (incluso in Windows 11 e in Windows 10 aggiornato). Aggiorna Windows e riprova."
LangString StartWithWindows ${LANG_ENGLISH} "Start with Windows"
LangString StartWithWindows ${LANG_ITALIAN} "Avvia con Windows"

; Chiude l'app in esecuzione prima di toccarne i file.
!macro QuitApp
  ${If} ${FileExists} "$INSTDIR\${EXE}"
    ExecWait '"$INSTDIR\${EXE}" --quit' $0
    ${If} $0 <> 0
      MessageBox MB_ICONSTOP "$(StillRunning)" /SD IDOK
      SetErrorLevel 2
      Quit
    ${EndIf}
  ${EndIf}
!macroend

Section "${NAME}" SecApp
  SectionIn RO
  !insertmacro QuitApp
  SetOutPath "$INSTDIR"
  File "..\out\${EXE}"
  File "..\out\${EXE}.config"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\${NAME}.lnk" "$INSTDIR\${EXE}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayName" "${NAME}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1
  ; Riscritto dalla sezione successiva, se selezionata. Stessa voce usata dal menu dell'app.
  DeleteRegValue HKCU "${RUN_KEY}" "MuteController"
SectionEnd

Section "$(StartWithWindows)" SecRun
  WriteRegStr HKCU "${RUN_KEY}" "MuteController" '"$INSTDIR\${EXE}"'
SectionEnd

Function .onInit
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} $0 < 528040
    MessageBox MB_ICONSTOP "$(NeedsNet)" /SD IDOK
    SetErrorLevel 3
    Quit
  ${EndIf}
  ; In aggiornamento rispetta la scelta già fatta sull'avvio automatico.
  ReadRegStr $0 HKCU "${UNINST_KEY}" "InstallLocation"
  ReadRegStr $1 HKCU "${RUN_KEY}" "MuteController"
  ${If} $0 != ""
  ${AndIf} $1 == ""
    !insertmacro UnselectSection ${SecRun}
  ${EndIf}
FunctionEnd

Section "Uninstall"
  !insertmacro QuitApp
  Delete "$INSTDIR\${EXE}"
  Delete "$INSTDIR\${EXE}.config"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${NAME}.lnk"
  Delete "$APPDATA\MuteController\settings.ini"
  Delete "$APPDATA\MuteController\log.txt"
  Delete "$APPDATA\MuteController\silence.wav"
  Delete "$APPDATA\MuteController\silence10.wav"
  RMDir "$APPDATA\MuteController"
  DeleteRegValue HKCU "${RUN_KEY}" "MuteController"
  DeleteRegKey HKCU "${UNINST_KEY}"
SectionEnd
