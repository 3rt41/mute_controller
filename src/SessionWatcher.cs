using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Media.Control;

namespace MuteController
{
    /// <summary>
    /// Osserva le sessioni multimediali di Windows: quella "corrente" è l'unica a ricevere i
    /// pulsanti Bluetooth. Va usato da thread MTA.
    /// </summary>
    sealed class SessionWatcher
    {
        GlobalSystemMediaTransportControlsSessionManager manager;
        Dictionary<string, string> last = new Dictionary<string, string>();
        readonly object gate = new object();
        string player = ""; // ultima altra app ad aver avuto i pulsanti

        /// <summary>App che riceve ora i pulsanti ("" = nessuna).</summary>
        public string Current { get; private set; } = "";
        public bool CurrentIsOurs => IsOurs(Current);
        static bool IsOurs(string id) => id.IndexOf("MuteController", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Restituisce i cambi di stato delle ALTRE app: una pressione finita a loro si vede qui.</summary>
        public List<string> Poll() { lock (gate) return PollLocked(); }

        List<string> PollLocked()
        {
            if (manager == null)
                manager = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().Result;
            Current = manager.GetCurrentSession()?.SourceAppUserModelId ?? "";
            if (Current != "" && !CurrentIsOurs) player = Current;
            var now = new Dictionary<string, string>();
            foreach (var s in manager.GetSessions())
            {
                string id = s.SourceAppUserModelId ?? "?";
                if (!IsOurs(id))
                    now[id] = s.GetPlaybackInfo()?.PlaybackStatus.ToString() ?? "?";
            }
            var changes = now.Where(p => last.TryGetValue(p.Key, out string old) && old != p.Value)
                .Select(p => $"{p.Key}: {last[p.Key]} -> {p.Value}").ToList();
            last = now;
            return changes;
        }

        /// <summary>Passa al player vero un pulsante arrivato a noi fuori dalle call. Null = nessun player.</summary>
        public string Forward(string button)
        {
            lock (gate)
            {
                PollLocked();
                var others = manager.GetSessions().Where(s => !IsOurs(s.SourceAppUserModelId ?? "")).ToList();
                var target = others.FirstOrDefault(s => s.SourceAppUserModelId == player) ?? others.FirstOrDefault();
                if (target == null) return null;
                // Lo stato play/pausa delle cuffie segue la nostra sessione, non il player: si inverte.
                var op = button == "next" ? target.TrySkipNextAsync()
                    : button == "previous" ? target.TrySkipPreviousAsync()
                    : button == "stop" ? target.TryStopAsync() : target.TryTogglePlayPauseAsync();
                return target.SourceAppUserModelId + (op.AsTask().Result ? "" : " (rifiutato)");
            }
        }
    }
}
