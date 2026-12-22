using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Media.Control;

namespace MuteController
{
    /// <summary>
    /// Osserva le sessioni multimediali di Windows: quella "corrente" è l'unica a ricevere i
    /// pulsanti Bluetooth. Va usato da thread MTA, una chiamata alla volta.
    /// </summary>
    sealed class SessionWatcher
    {
        GlobalSystemMediaTransportControlsSessionManager manager;
        Dictionary<string, string> last = new Dictionary<string, string>();

        /// <summary>App che riceve ora i pulsanti ("" = nessuna).</summary>
        public string Current { get; private set; } = "";
        public bool CurrentIsOurs => Current.IndexOf("MuteController", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Restituisce i cambi di stato delle ALTRE app: una pressione finita a loro si vede qui.</summary>
        public List<string> Poll()
        {
            if (manager == null)
                manager = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().Result;
            Current = manager.GetCurrentSession()?.SourceAppUserModelId ?? "";
            var now = new Dictionary<string, string>();
            foreach (var s in manager.GetSessions())
            {
                string id = s.SourceAppUserModelId ?? "?";
                if (id.IndexOf("MuteController", StringComparison.OrdinalIgnoreCase) < 0)
                    now[id] = s.GetPlaybackInfo()?.PlaybackStatus.ToString() ?? "?";
            }
            var changes = now.Where(p => last.TryGetValue(p.Key, out string old) && old != p.Value)
                .Select(p => $"{p.Key}: {last[p.Key]} -> {p.Value}").ToList();
            last = now;
            return changes;
        }
    }
}
