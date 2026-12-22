# Prova l'installer su Windows. Installa e DISINSTALLA l'app: pensato per la CI.
$ErrorActionPreference = 'Stop'
$dir = "$env:LOCALAPPDATA\Programs\MuteController"
$exe = "$dir\MuteController.exe"
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$uninst = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MuteController'
$lnk = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Mute Controller.lnk"
function Check($ok, $what) { if ($ok) { "OK   $what" } else { throw "FAIL $what" } }
function Run($file, $arguments) {
  $p = if ($arguments) { Start-Process $file $arguments -PassThru } else { Start-Process $file -PassThru }
  if (-not $p.WaitForExit(60000)) { $p.Kill(); throw "timeout: $file $arguments" }
  $p.ExitCode
}
function AutoStart { (Get-ItemProperty $run -ErrorAction Ignore).MuteController }

Check ((Run .\MuteController-Setup.exe '/S') -eq 0) 'installazione'
Check ((Test-Path $exe) -and (Test-Path $lnk) -and (Test-Path $uninst)) 'file, collegamento, voce in App installate'
Check ((AutoStart) -eq "`"$exe`"") 'avvio con Windows'

$code = Run $exe @('--selftest', 'result.txt')
Get-Content result.txt
Check ($code -eq 0) 'self-test'

# Windows puo aver gia avviato l'app (avvio automatico): il test deve partire da zero.
$null = Run $exe '--quit'
$app = Start-Process $exe -PassThru
Start-Sleep 4
Check (-not $app.HasExited) 'app in esecuzione'
Check ((Run $exe @()) -eq 0) 'secondo avvio esce subito'
Remove-ItemProperty $run MuteController
$sw = [Diagnostics.Stopwatch]::StartNew()
$code = Run .\MuteController-Setup.exe '/S'
"Aggiornamento: codice $code in $($sw.ElapsedMilliseconds) ms"
Get-Content "$env:APPDATA\MuteController\log.txt" -Tail 8
Check ($code -eq 0) 'aggiornamento con app aperta'
Check ($sw.ElapsedMilliseconds -lt 9000) 'app chiusa senza attese'
Check ($app.WaitForExit(1000) -and $app.ExitCode -eq 0) 'app chiusa in modo pulito'
Check (-not (AutoStart)) 'scelta sull avvio automatico rispettata'

$app = Start-Process $exe -PassThru
Start-Sleep 4
# _?= evita la copia in TEMP, cosi si puo attendere la fine; per questo Uninstall.exe resta.
Check ((Run "$dir\Uninstall.exe" "/S _?=$dir") -eq 0) 'disinstallazione con app aperta'
Check $app.WaitForExit(1000) 'app chiusa dalla disinstallazione'
Check (-not ((Test-Path $exe) -or (Test-Path $lnk) -or (Test-Path $uninst) -or (Test-Path "$env:APPDATA\MuteController"))) 'nessun residuo'
