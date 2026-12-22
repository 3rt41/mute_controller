# Mute Controller

App per Windows 10/11 che, con le CMF Buds Pro 2 connesse via Bluetooth, usa la **rotella del case** per **attivare e disattivare il microfono durante le call**. Due modi:

- **uno scatto e subito uno indietro** (entro un secondo e mezzo): il volume torna dov'era. Se è già al massimo, parti girando verso il basso;
- **una pressione** della rotella, anche con il microfono delle cuffie in uso.

- Agisce solo sul microfono: l'audio di sistema e il volume non vengono toccati.
- Funziona con qualsiasi app di call (Teams, Zoom, Meet…), perché agisce sul microfono a livello di Windows. Per questo l'icona del microfono *dentro* l'app di call può restare "attiva".
- Fuori dalle call la rotella fa quello che faceva prima: play/pausa viene passato al player.
- Con le cuffie connesse l'app tiene aperto un audio silenzioso, che serve a ricevere la pressione (si ferma dopo 5 minuti di PC inutilizzato). Se le cuffie sono collegate anche al telefono, può ritardarne l'audio.

## Uso

1. Nell'app **Nothing X** sul telefono, imposta la *pressione singola* della Smart Dial su **Play/Pausa**.
2. Scarica ed esegui [`MuteController-Setup.exe`](https://github.com/3rt41/mute_controller/raw/492ab65b7548f1804f9d4f0707c65a79c07c57d9/download/MuteController-Setup.exe): non servono permessi di amministratore e puoi scegliere l'avvio con Windows. L'installer non è firmato, quindi SmartScreen può mostrare un avviso. Si disinstalla da *Impostazioni → App*.
3. Entra in una call e gira la rotella di uno scatto e subito indietro, oppure premila. Un avviso a schermo e un suono confermano il cambio.

Icona vicino all'orologio: grigia = nessuna call, verde = microfono attivo, rossa = microfono disattivato.
A fine call (dopo 10 secondi senza app che usano il microfono) il microfono torna attivo.

## Se la pressione non fa nulla

- Usa lo scatto avanti e indietro: non dipende dalla pressione.
- Se in una call usi lo scatto e non arriva nessuna pressione, dalla call successiva l'app prova da sola l'altra modalità, finché non trova quella giusta.
- **Pressione in modalità telefono**, nel menu, dichiara la call alle cuffie e usa il loro comando telefonico come toggle. Un'app di call che gestisce lo stesso comando potrebbe invece chiudere la call: provala prima in una call di prova e, se succede, disattivala.
- Se le cuffie sono collegate anche al telefono, la pressione può andare al telefono: disattiva lì il Bluetooth e riprova.
- **Registro in tempo reale** (doppio clic sull'icona): mostra ogni comando della rotella nel momento in cui arriva e cosa ne fa l'app. **Copia tutto** prepara il testo da incollare in una segnalazione.
- Tasto destro sull'icona → **Trova la pressione…**: chiede di premere a tempo, prova le quattro modalità di ascolto e salva quella in cui la rotella viene ricevuta. Se nessuna funziona, le cuffie non inviano la pressione con il microfono attivo: usa lo scatto avanti e indietro.
- Se in call le cuffie non inviano la pressione, si può provare a tenerle in modalità musica: `control printers` → proprietà delle cuffie → *Servizi* → togli **Telefonia mani libere**, ricollega le cuffie e in call usa il microfono del PC (quello delle cuffie non sarà disponibile). Soluzione non ancora verificata.
- Se arriva un pulsante diverso da play/pausa: **Impara pulsante…**.
- Se hai rinominato le cuffie, correggi `headset=` in **Apri impostazioni**.

Nota: durante una call anche il tasto play/pausa della tastiera attiva e disattiva il microfono.

## Compilazione

Servono l'SDK .NET 8 (o successivo) e NSIS:

```bash
dotnet build src -c Release -o out && mkdir -p dist && makensis installer/MuteController.nsi
```

GitHub Actions compila l'installer a ogni push e lo prova su Windows (`installer/test.ps1`).
`MuteController.exe --selftest risultato.txt` verifica i componenti sul PC; va eseguito senza call aperte.

## Riconoscimenti

Il modo di ricevere la pressione dalla sessione multimediale è ispirato a [Dial Control](https://github.com/Yuvraj675/dial-control) (licenza MIT).
