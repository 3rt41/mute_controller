; Compilazione: makensis installer/MuteController.nsi  (dopo: dotnet build src -c Release -o out)
Unicode true
!include MUI2.nsh
!include LogicLib.nsh
!include Sections.nsh

!define NAME "Mute Controller"
!define VERSION "1.16.0"
!define EXE "MuteController.exe"
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\MuteController"
!define RUN_KEY "Software\Microsoft\Windows\CurrentVersion\Run"

Name "${NAME}"
OutFile "..\dist\MuteController-Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\MuteController"
RequestExecutionLevel user
SetCompressor /SOLID lzma
VIProductVersion "${VERSION}.0"
VIAddVersionKey ProductName "${NAME}"
VIAddVersionKey ProductVersion "${VERSION}"
VIAddVersionKey FileVersion "${VERSION}"
VIAddVersionKey FileDescription "Installazione di ${NAME}"
VIAddVersionKey LegalCopyright ""

!define MUI_WELCOMEPAGE_TEXT "Con le CMF Buds Pro 2 connesse, la rotella del case attiva e disattiva il microfono durante le call: premila, oppure girala di uno scatto e subito indietro.$\r$\n$\r$\nPer usare la pressione, nell'app Nothing X sul telefono imposta la pressione singola della Smart Dial su Play/Pausa.$\r$\n$\r$\nSe hai già avviato una versione senza installer, chiudila dall'icona vicino all'orologio (tasto destro, Esci)."
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Italian"

; Chiude l'app in esecuzione prima di toccarne i file.
!macro QuitApp
  ${If} ${FileExists} "$INSTDIR\${EXE}"
    ExecWait '"$INSTDIR\${EXE}" --quit' $0
    ${If} $0 <> 0
      MessageBox MB_ICONSTOP "${NAME} è ancora in esecuzione. Chiudilo dall'icona vicino all'orologio e riprova." /SD IDOK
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

Section "Avvia con Windows" SecRun
  WriteRegStr HKCU "${RUN_KEY}" "MuteController" '"$INSTDIR\${EXE}"'
SectionEnd

Function .onInit
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} $0 < 528040
    MessageBox MB_ICONSTOP "Serve .NET Framework 4.8 (incluso in Windows 11 e in Windows 10 aggiornato). Aggiorna Windows e riprova." /SD IDOK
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
