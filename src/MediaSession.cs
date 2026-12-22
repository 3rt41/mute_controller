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
    /// </summary>
    sealed class MediaSession : IDisposable
    {
        readonly MediaPlayer player;
        readonly SystemMediaTransportControls controls;
        readonly Action<string> onButton;

        public MediaSession(Action<string> onButton)
        {
            this.onButton = onButton;
            string path = Path.Combine(Settings.Folder, "silence.wav");
            File.WriteAllBytes(path, Wav.Tone(0, 2000));

            player = new MediaPlayer { IsLoopingEnabled = true };
            player.MediaFailed += (s, e) => Log.Write("Sessione multimediale: " + e.Error + " " + e.ErrorMessage);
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
            // Sempre "Playing": ogni pressione della rotella resta un comando per noi.
            controls.PlaybackStatus = MediaPlaybackStatus.Playing;
        }

        void Pressed(SystemMediaTransportControls s, SystemMediaTransportControlsButtonPressedEventArgs e) =>
            onButton(e.Button.ToString().ToLowerInvariant());

        public void Dispose()
        {
            controls.ButtonPressed -= Pressed;
            controls.PlaybackStatus = MediaPlaybackStatus.Closed;
            controls.IsEnabled = false;
            player.Dispose();
        }
    }
}
