using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace MuteController
{
    /// <summary>
    /// Riconosce il microfono spento dentro le cuffie. Misurato sulle Buds Pro 2: da spento il livello è fisso a
    /// 0,00003 (un solo passo dei campioni a 16 bit), da acceso il fondo di rumore resta sopra 0,00018. Il tempo di conferma parte corto e si regola da
    /// solo: se un "piatto" finisce troppo presto per essere una doppia pressione, era una pausa e si allunga.
    /// </summary>
    sealed class MuteDetector
    {
        public const int StartMs = 200, MinMs = 150, MaxMs = 1500;
        const float Flat = 0.00006f, Strong = 0.002f;
        const int NoiseMs = 50, SettleMs = 1500, SettleNoiseMs = 400, WeakMs = 1200, TooShortMs = 900, RealMs = 3000;
        long flatSince = -1, noiseSince = -1, mutedAt;
        float strongest;
        bool heard;

        public MuteDetector(int confirmMs) { ConfirmMs = confirmMs; }
        public bool Muted { get; private set; }
        public int ConfirmMs { get; private set; }

        /// <returns>Vero se lo stato è cambiato.</returns>
        public bool Feed(float peak, long now)
        {
            if (peak < Flat)
            {
                noiseSince = -1;
                if (flatSince < 0) flatSince = now;
                if (!heard || Muted || now - flatSince < ConfirmMs) return false;
                Muted = true;
                mutedAt = now;
                return true;
            }
            flatSince = -1;
            if (noiseSince < 0) { noiseSince = now; strongest = 0; }
            strongest = Math.Max(strongest, peak);
            // Basta il fondo di rumore, se continua: non serve la voce, e un disturbo isolato non conta.
            if (now - noiseSince < NoiseMs) return false;
            heard = true;
            if (!Muted) return false;
            // Appena spente, le cuffie mandano ancora per circa mezzo secondo un residuo intorno a 0,0002: non è una
            // riaccensione. Quelle vere partono da 0,003, o almeno durano.
            int needed = strongest < Strong ? WeakMs : noiseSince - mutedAt < SettleMs ? SettleNoiseMs : NoiseMs;
            if (now - noiseSince < needed) return false;
            Muted = false;
            long lasted = noiseSince - mutedAt;
            if (lasted < TooShortMs) ConfirmMs = Math.Min(MaxMs, ConfirmMs * 3 / 2);
            else if (lasted > RealMs) ConfirmMs = Math.Max(MinMs, ConfirmMs * 9 / 10);
            return true;
        }

        /// <summary>Quando il microfono è spento in Windows il livello non dice nulla.</summary>
        public void Skip() => flatSince = noiseSince = -1;
    }

    /// <summary>Segue il livello del microfono delle cuffie mentre l'app di call lo usa.</summary>
    sealed class MicMeter : IDisposable
    {
        const int PollMs = 10, ReopenMs = 30000;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly string headset;
        readonly Func<bool> mutedInWindows;
        readonly Action<bool> onChange;

        public MicMeter(string headset, Func<bool> mutedInWindows, Action<bool> onChange)
        {
            this.headset = headset;
            this.mutedInWindows = mutedInWindows;
            this.onChange = onChange;
            var thread = new Thread(Run) { IsBackground = true, Name = "Livello microfono" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        void Run()
        {
            var detector = new MuteDetector(Settings.FlatMs);
            var clock = Stopwatch.StartNew();
            while (!stop.WaitOne(0))
            {
                try
                {
                    using (var meter = new MicLevel(headset))
                    {
                        long opened = clock.ElapsedMilliseconds;
                        while (clock.ElapsedMilliseconds - opened < ReopenMs)
                        {
                            float peak = meter.Read();
                            long now = clock.ElapsedMilliseconds;
                            bool off = mutedInWindows();
                            if (off) detector.Skip();
                            else if (detector.Feed(peak, now))
                            {
                                onChange(detector.Muted);
                                Log.Write((detector.Muted ? L.T("Doppia pressione: microfono SPENTO dalle cuffie", "Double press: microphone OFF in the earbuds") : L.T("Doppia pressione: microfono ACCESO dalle cuffie", "Double press: microphone ON in the earbuds"))
                                    + $" ({peak:0.000000}, {detector.ConfirmMs} ms)");
                                if (Settings.FlatMs != detector.ConfirmMs) { Settings.FlatMs = detector.ConfirmMs; Settings.Save(); }
                            }
                            if (stop.WaitOne(PollMs)) return;
                        }
                    }
                }
                catch (Exception e)
                {
                    Log.WriteOnce(L.T("Livello microfono: ", "Microphone level: ") + e.Message);
                    if (stop.WaitOne(1000)) return;
                }
            }
        }

        public void Dispose() => stop.Set();
    }

    /// <summary>Win+Alt+K: il comando di Windows 11 per il mute dell'app di call, anche se non è in primo piano.</summary>
    static class CallMute
    {
        public static void Toggle()
        {
            byte[] keys = { 0x5B, 0x12, 0x4B }; // Win, Alt, K
            var inputs = new Input[6];
            for (int i = 0; i < 3; i++)
            {
                inputs[i] = Key(keys[i], false);
                inputs[5 - i] = Key(keys[i], true);
            }
            if (SendInput(6, inputs, Marshal.SizeOf(typeof(Input))) != 6) Log.Write(L.T("Win+Alt+K non inviato: ", "Win+Alt+K not sent: ") + Marshal.GetLastWin32Error());
        }

        static Input Key(byte code, bool up) => new Input { Type = 1, Key = code, Flags = (up ? 2u : 0) | (code == 0x5B ? 1u : 0) };

        public static int InputSize => Marshal.SizeOf(typeof(Input));

        [StructLayout(LayoutKind.Explicit, Size = 40)] // INPUT a 64 bit
        struct Input
        {
            [FieldOffset(0)] public int Type;
            [FieldOffset(8)] public ushort Key;
            [FieldOffset(12)] public uint Flags;
        }
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, Input[] inputs, int size);
    }
}
