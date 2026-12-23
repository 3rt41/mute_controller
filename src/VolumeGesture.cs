using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace MuteController
{
    /// <summary>
    /// Riconosce "uno scatto e subito indietro": il volume, fermo da un po', si muove e torna al
    /// valore di partenza entro poco. Le normali regolazioni non tornano al punto di partenza.
    /// </summary>
    sealed class VolumeGesture
    {
        const int StillMs = 700, MaxMs = 1500;
        const float Tolerance = 0.012f;
        float? rest;           // volume prima del movimento
        float last;
        long lastChange, moveStart = -1;

        public bool Feed(float level, long now)
        {
            if (rest == null) { rest = last = level; lastChange = now; return false; }
            bool changed = Math.Abs(level - last) > 0.0005f;
            if (changed)
            {
                if (moveStart < 0 && now - lastChange >= StillMs) { rest = last; moveStart = now; }
                last = level;
                lastChange = now;
                if (moveStart >= 0 && now - moveStart <= MaxMs && Math.Abs(level - rest.Value) <= Tolerance)
                {
                    moveStart = -1;
                    return true;
                }
            }
            else if (now - lastChange >= StillMs && (moveStart < 0 || now - moveStart > MaxMs)) moveStart = -1;
            return false;
        }
    }

    /// <summary>Segue il volume delle cuffie durante la call, su un thread dedicato.</summary>
    sealed class VolumeWatcher : IDisposable
    {
        const int PollMs = 40, ReopenMs = 5000;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly string headset;
        readonly Action onGesture;

        public VolumeWatcher(string headset, Action onGesture)
        {
            this.headset = headset;
            this.onGesture = onGesture;
            var thread = new Thread(Run) { IsBackground = true, Name = "Volume" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        void Run()
        {
            var gestures = new Dictionary<string, VolumeGesture>();
            var clock = Stopwatch.StartNew();
            while (!stop.WaitOne(0))
            {
                try
                {
                    // Riaperto ogni tanto: passando in modalità chiamata i dispositivi possono cambiare.
                    using (var volumes = new HeadsetVolumes(headset))
                    {
                        long opened = clock.ElapsedMilliseconds;
                        while (clock.ElapsedMilliseconds - opened < ReopenMs)
                        {
                            foreach (var v in volumes.Read())
                            {
                                if (!gestures.TryGetValue(v.Key, out var g)) gestures[v.Key] = g = new VolumeGesture();
                                if (g.Feed(v.Value, clock.ElapsedMilliseconds)) onGesture();
                            }
                            if (stop.WaitOne(PollMs)) return;
                        }
                    }
                }
                catch (Exception e)
                {
                    Log.WriteOnce(L.T("Lettura volume: ", "Reading volume: ") + e.Message);
                    if (stop.WaitOne(1000)) return;
                }
            }
        }

        public void Dispose() => stop.Set();
    }
}
