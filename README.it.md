[English](README.md) · **Italiano**

# Mute Controller

**Attiva e disattiva il microfono in call con la rotella del case delle CMF Buds Pro 2.** App gratuita per Windows, in italiano e inglese.

![La rotella del case con la scritta "Microfono DISATTIVATO"](docs/cover-it.png)

### [⬇ Scarica per Windows](https://github.com/3rt41/mute_controller/raw/main/download/MuteController-Setup.exe)

## Come funziona

In call, fai una di queste due cose:

- **Premi due volte la rotella, velocemente.** Le cuffie spengono il loro microfono e te lo dicono a voce; l'app aggiorna Teams.
- **Gira la rotella di uno scatto e subito indietro.** Il volume resta dov'era e Windows cambia lo stato del microfono. Se il volume è al massimo, parti girando verso il basso.

Cambia solo il microfono: l'audio di sistema e il volume non vengono toccati. A fine call la rotella torna a fare quello che faceva prima.

## Installazione

> [!IMPORTANT]
> **Fondamentale: senza questo la doppia pressione non funziona.** Nell'app **Nothing X** sul telefono, apri i comandi della rotella del case e imposta la **doppia pressione, in chiamata** su **attiva/disattiva microfono**.

1. In Nothing X, imposta la doppia pressione in chiamata come indicato qui sopra. Poi chiudi Nothing X.
2. Collega le CMF Buds Pro 2 al PC via Bluetooth.
3. Avvia [`MuteController-Setup.exe`](https://github.com/3rt41/mute_controller/raw/main/download/MuteController-Setup.exe). Non servono permessi di amministratore. Non è firmato, quindi SmartScreen può chiedere conferma: scegli **Ulteriori informazioni**, poi **Esegui comunque**.
4. Entra in una call e premi due volte la rotella.

L'icona vicino all'orologio è grigia fuori dalle call, verde con il microfono attivo e rossa con il microfono disattivato. Con un doppio clic si apre il registro in tempo reale.

L'app segue la lingua di Windows: italiano se Windows è in italiano, altrimenti inglese. Per sceglierla a mano, scrivi `language=it` o `language=en` in **Apri impostazioni** e riavvia l'app.

## Requisiti e limiti

- Provata con le **CMF Buds Pro 2** e **Microsoft Teams** su **Windows 11**.
- Dopo la doppia pressione l'app di call viene aggiornata con **Win+Alt+K**, una scorciatoia di Windows 11. Nelle app che non la supportano le cuffie spengono comunque il microfono, ma l'icona non cambia.
- Win+Alt+K *inverte* lo stato. Se usi anche il pulsante di Teams o la rotazione, i due possono trovarsi al contrario: un clic sul microfono in Teams li riallinea.
- La pressione singola in call non fa nulla: le cuffie la ignorano.

## Se qualcosa non va

- **La pressione non fa nulla.** Per prima cosa controlla che in Nothing X la doppia pressione *in chiamata* sia su attiva/disattiva microfono. Poi guarda il registro: a call iniziata, deve comparire **Canale cuffie: PRONTO**. Se non compare, chiudi Nothing X sul telefono: potrebbe tenere occupato il collegamento.
- **Hai rinominato le cuffie.** Correggi `headset=` in **Apri impostazioni**.
- **Altro.** Apri il registro, scegli **Copia tutto** e incolla il testo in una [segnalazione](https://github.com/3rt41/mute_controller/issues). Prima controllalo: contiene i nomi dei dispositivi.

Durante una call anche il tasto play/pausa della tastiera attiva e disattiva il microfono.

Per la compilazione e i riconoscimenti vedi il [README in inglese](README.md#build).

Progetto indipendente, non collegato a Nothing, CMF o Microsoft.
