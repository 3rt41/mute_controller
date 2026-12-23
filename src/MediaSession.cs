using System;
using System.IO;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace MuteController
{
    /// <summary>
    /// Sessione multimediale silenziosa. Windows consegna play/pausa delle cuffie Bluetooth
    /// alla sessione in riproduzione, spesso senza generare alcun tasto: durante la call
    /// quella sessione siamo noi, quindi riceviamo la pressione al posto del player musicale.
    /// Schema (stato play/pausa speculare) ispirato a
    /// Dial Control, https://github.com/Yuvraj675/dial-control (MIT).
    /// </summary>
    sealed class MediaSession : IDisposable
    {
        readonly MediaPlayer player;
        readonly SystemMediaTransportControls controls;
        readonly Action<string> onButton;

        public MediaSession(Action<string> onButton)
        {
            this.onButton = onButton;
            // Mai riscriverlo: resta bloccato dalla sessione appena chiusa e la riapertura fallirebbe.
            string path = Path.Combine(Settings.Folder, "silence10.wav");
            if (!File.Exists(path)) File.WriteAllBytes(path, Wav.Tone(0, 10000));

            player = new MediaPlayer { IsLoopingEnabled = true };
            player.MediaFailed += (s, e) => Log.Write(L.T("Sessione multimediale: ", "Media session: ") + e.Error + " " + e.ErrorMessage);
            player.CommandManager.IsEnabled = false; // i pulsanti li gestiamo noi
            controls = player.SystemMediaTransportControls;
            controls.IsEnabled = controls.IsPlayEnabled = controls.IsPauseEnabled = true;
            controls.IsStopEnabled = controls.IsNextEnabled = controls.IsPreviousEnabled = true;
            controls.ButtonPressed += Pressed;
            controls.DisplayUpdater.Type = MediaPlaybackType.Music;
            controls.DisplayUpdater.MusicProperties.Title = "Mute Controller";
            controls.DisplayUpdater.Update();
            player.Source = MediaSource.CreateFromUri(new Uri(path));
            player.Play();
            controls.PlaybackStatus = MediaPlaybackStatus.Playing;
        }

        void Pressed(SystemMediaTransportControls s, SystemMediaTransportControlsButtonPressedEventArgs e)
        {
            // Le cuffie alternano pausa e play in base allo stato che Windows comunica loro: va
            // aggiornato come farebbe un vero player, altrimenti una pressione su due può perdersi.
            // L'audio silenzioso intanto continua, così la sessione resta viva.
            if (e.Button == SystemMediaTransportControlsButton.Play) controls.PlaybackStatus = MediaPlaybackStatus.Playing;
            else if (e.Button == SystemMediaTransportControlsButton.Pause || e.Button == SystemMediaTransportControlsButton.Stop)
                controls.PlaybackStatus = MediaPlaybackStatus.Paused;
            onButton(e.Button.ToString().ToLowerInvariant());
        }

        public void Dispose()
        {
            controls.ButtonPressed -= Pressed;
            controls.PlaybackStatus = MediaPlaybackStatus.Closed;
            controls.IsEnabled = false;
            player.Dispose();
        }
    }
}
