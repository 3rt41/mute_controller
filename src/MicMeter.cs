using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace MuteController
{
    /// <summary>
    /// Riconosce il microfono spento dentro le cuffie: il segnale di un microfono acceso, anche in silenzio, ha
    /// sempre un fondo di rumore; da spento diventa piatto. Lo stato cambia solo dopo un tratto continuo.
    /// </summary>
    sealed class MuteDetector
    {
        const float Flat = 0.0004f, Alive = 0.0015f;
        const int FlatMs = 800, FlipLimit = 6, FlipMs = 30000;
        readonly Queue<long> flips = new Queue<long>();
        long flatSince = -1;
        int above;
        bool heard;

        public bool Muted { get; private set; }
        /// <summary>Troppi cambi ravvicinati: le cuffie danno silenzio piatto anche da accese, il metodo non vale.</summary>
        public bool Unreliable { get; private set; }

        /// <returns>Vero se lo stato è cambiato.</returns>
        public bool Feed(float peak, long now)
        {
            if (Unreliable) return false;
            above = peak >= Flat ? above + 1 : 0;
            if (peak >= Alive || (Muted && above >= 3)) // anche il solo fondo di rumore, se continua: senza attendere la voce
            {
                heard = true;
                flatSince = -1;
                return Muted && Flip(now);
            }
            if (peak >= Flat) { flatSince = -1; return false; }
            if (flatSince < 0) flatSince = now;
            return heard && !Muted && now - flatSince >= FlatMs && Flip(now);
        }

        /// <summary>Quando il microfono è spento in Windows il livello non dice nulla.</summary>
        public void Skip() => flatSince = -1;

        bool Flip(long now)
        {
            Muted = !Muted;
            flips.Enqueue(now);
            while (now - flips.Peek() > FlipMs) flips.Dequeue();
            if (flips.Count > FlipLimit) Unreliable = true;
            return true;
        }
    }

    /// <summary>Segue il livello del microfono delle cuffie mentre l'app di call lo usa.</summary>
    sealed class MicMeter : IDisposable
    {
        const int PollMs = 30, ReportMs = 2000, ReportFor = 90000, ReopenMs = 5000;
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
            var detector = new MuteDetector();
            var clock = Stopwatch.StartNew();
            long reported = 0;
            float low = 1, high = 0;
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
                            low = Math.Min(low, peak);
                            high = Math.Max(high, peak);
                            if (now - reported >= ReportMs)
                            {
                                if (now < ReportFor) Log.Write($"Livello microfono: {low:0.00000} - {high:0.00000}{(off ? " (spento in Windows)" : "")}");
                                reported = now;
                                low = 1;
                                high = 0;
                            }
                            if (off) detector.Skip();
                            else if (detector.Feed(peak, now))
                            {
                                Log.Write("Dal livello del microfono: " + (detector.Muted ? "SPENTO" : "ACCESO") + " dalle cuffie");
                                onChange(detector.Muted);
                                if (detector.Unreliable) Log.Write("Livello del microfono non affidabile: non lo uso più in questa call");
                            }
                            if (stop.WaitOne(PollMs)) return;
                        }
                    }
                }
                catch (Exception e)
                {
                    Log.WriteOnce("Livello microfono: " + e.Message);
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
            if (SendInput(6, inputs, Marshal.SizeOf(typeof(Input))) != 6) Log.Write("Win+Alt+K non inviato: " + Marshal.GetLastWin32Error());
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
