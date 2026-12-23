**English** · [Italiano](README.it.md)

# Mute Controller

**Mute and unmute your microphone in calls with the dial on the CMF Buds Pro 2 charging case.** Free app for Windows, in English and Italian.

![The dial on the case with the "Microphone OFF" label](docs/cover-en.png)

### [⬇ Download for Windows](https://github.com/3rt41/mute_controller/raw/main/download/MuteController-Setup.exe)

## How it works

In a call, do one of these:

- **Press the dial twice, quickly.** The earbuds switch their own microphone off and tell you by voice; the app updates Teams.
- **Turn the dial one click and straight back.** The volume ends where it was, and Windows switches the microphone. If the volume is at its maximum, start by turning it down.

Only the microphone changes: system sound and volume are left alone. When the call ends, the dial goes back to what it did before.

## Install

> [!IMPORTANT]
> **Required, or the double press will not work.** In the **Nothing X** app on your phone, open the controls of the charging case dial and set **double press, during a call** to **mute/unmute microphone**.

1. In Nothing X, set the double press during a call as described above. Then close Nothing X.
2. Connect the CMF Buds Pro 2 to your PC over Bluetooth.
3. Run [`MuteController-Setup.exe`](https://github.com/3rt41/mute_controller/raw/main/download/MuteController-Setup.exe). It needs no administrator rights. It is not signed, so SmartScreen may ask: choose **More info**, then **Run anyway**.
4. Join a call and press the dial twice.

The icon next to the clock is grey outside calls, green when the microphone is on and red when it is off. Double-click it for the live log.

The app follows the Windows display language: Italian if Windows is in Italian, English otherwise. To force one, set `language=it` or `language=en` in **Open settings** and restart the app.

## Requirements and limits

- Tested with the **CMF Buds Pro 2** and **Microsoft Teams** on **Windows 11**.
- After a double press the call app is updated with **Win+Alt+K**, a Windows 11 shortcut. In apps that do not support it, the earbuds still cut the microphone but the app's icon does not change.
- Win+Alt+K *toggles*. If you also mute from Teams or with the turn gesture, the two can end up reversed: click the microphone in Teams once to realign them.
- A single press does nothing in a call: the earbuds ignore it.

## Troubleshooting

- **The press does nothing.** First check that in Nothing X the double press *during a call* is set to mute/unmute microphone. Then look at the live log: it should show **Headset channel: READY** once a call has started. If it does not, close Nothing X on your phone: it may be holding the connection.
- **You renamed the earbuds.** Change `headset=` in **Open settings**.
- **Something else.** Open the live log, choose **Copy all** and paste it into an [issue](https://github.com/3rt41/mute_controller/issues). Check it first: it contains device names.

During a call, the play/pause key on your keyboard toggles the microphone too.

## Build

You need the .NET 8 SDK or later, and NSIS:

```bash
dotnet build src -c Release -o out && mkdir -p dist && makensis installer/MuteController.nsi
```

GitHub Actions builds the installer on every push and tests it on Windows (`installer/test.ps1`).

## Credits

Receiving the press through the media session is inspired by [Dial Control](https://github.com/Yuvraj675/dial-control) (MIT). The earbuds protocol is documented by [ear-web](https://github.com/radiance-project/ear-web) and [BudsLink](https://github.com/maniacx/BudsLink).

Independent project, not affiliated with Nothing, CMF or Microsoft.
