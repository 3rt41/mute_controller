# Mute Controller

App per Windows 10/11 che, con le CMF Buds Pro 2 connesse via Bluetooth, usa la **pressione della rotella del case** per **attivare e disattivare il microfono durante le call**.

- Agisce solo sul microfono: l'audio di sistema e il volume non vengono toccati.
- Funziona con qualsiasi app di call (Teams, Zoom, Meet…), perché agisce sul microfono a livello di Windows. Per questo l'icona del microfono *dentro* l'app di call può restare "attiva".
- Fuori dalle call la rotella fa quello che faceva prima.

## Uso

1. Nell'app **Nothing X** sul telefono, imposta la *pressione singola* della Smart Dial su **Play/Pausa**.
2. Scarica ed esegui [`MuteController-Setup.exe`](https://github.com/3rt41/mute_controller/raw/9306a6c1c1bd06bbe34742fd95b0de1a6b5ab2be/download/MuteController-Setup.exe): non servono permessi di amministratore e puoi scegliere l'avvio con Windows. L'installer non è firmato, quindi SmartScreen può mostrare un avviso. Si disinstalla da *Impostazioni → App*.
3. Entra in una call e premi la rotella. Un avviso a schermo e un suono confermano il cambio.

Icona vicino all'orologio: grigia = nessuna call, verde = microfono attivo, rossa = microfono disattivato.
A fine call (dopo 10 secondi senza app che usano il microfono) il microfono torna attivo.

## Se la pressione non fa nulla

- Durante una call di prova: tasto destro sull'icona → **Impara pulsante…** → premi la rotella.
- Se non viene rilevato niente, in chiamata le cuffie non inviano la pressione al PC. Scegli nell'app di call il **microfono del PC** invece di quello delle cuffie, così queste restano in modalità musica, e riprova.
- **Apri registro eventi** mostra che cosa arriva a ogni pressione.
- Se hai rinominato le cuffie, correggi `headset=` in **Apri impostazioni**.

Nota: durante una call anche il tasto play/pausa della tastiera attiva e disattiva il microfono.

## Compilazione

Servono l'SDK .NET 8 (o successivo) e NSIS:

```bash
dotnet build src -c Release -o out && mkdir -p dist && makensis installer/MuteController.nsi
```

GitHub Actions compila l'installer a ogni push e lo prova su Windows (`installer/test.ps1`).
`MuteController.exe --selftest risultato.txt` verifica i componenti sul PC; va eseguito senza call aperte.
