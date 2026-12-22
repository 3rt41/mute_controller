using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Media.Control;

namespace MuteController
{
    /// <summary>MuteController.exe --selftest risultato.txt — verifica i componenti sul PC reale, senza cuffie.</summary>
    static class SelfTest
    {
        public static int Run(string output)
        {
            var lines = new List<string>();
            bool ok = true;
            void Test(string name, Func<string> body)
            {
                string result;
                try { result = body(); }
                catch (Exception e) { ok = false; result = "FAIL " + e; }
                lines.Add(name + ": " + result);
            }
            Test("hook", Hook);
            Test("hid", () => { using (new RawButtons(_ => { })) return "OK"; });
            Test("audio", AudioTest);
            Test("sessione", Session);
            File.WriteAllLines(output, lines);
            return ok ? 0 : 1;
        }

        static void Require(bool condition, string what) { if (!condition) throw new Exception(what); }

        static bool WaitFor(Func<bool> condition, int ms)
        {
            var t = Stopwatch.StartNew();
            while (!condition() && t.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(10); }
            return condition();
        }

        static string Hook()
        {
            string got = null;
            using (new KeyboardHook(id => { got = id; return true; }))
            {
                keybd_event(0xB3, 0, 0, IntPtr.Zero);
                keybd_event(0xB3, 0, 2, IntPtr.Zero);
                Require(WaitFor(() => got != null, 3000), "tasto non intercettato");
            }
            Require(got == "playpause", got);
            return "OK";
        }

        static string AudioTest()
        {
            AudioState State() => Task.Run(() => Audio.GetState(Settings.Headset)).Result;
            bool? Toggle() => Task.Run(() => Audio.ToggleMute()).Result;

            var names = Task.Run(() => Audio.DeviceNames()).Result;
            if (waveInGetNumDevs() == 0) return "SALTATO (nessun microfono)";
            Require(!State().MicInUse, "microfono già in uso: chiudi le call prima del test");
            var format = new WaveFormat { Tag = 1, Channels = 1, Rate = 16000, Bytes = 32000, Align = 2, Bits = 16 };
            Require(waveInOpen(out IntPtr mic, -1, ref format, IntPtr.Zero, IntPtr.Zero, 0) == 0, "waveInOpen");
            waveInStart(mic);
            Require(WaitFor(() => State().MicInUse, 5000), "uso del microfono non rilevato");
            bool? first = Toggle(), second = Toggle();
            Require(first != null && second == !first, $"toggle: {first} {second}");
            if (second == true) Toggle();
            Require(Toggle() == true, "mute");
            Task.Run(() => Audio.RestoreMuted()).Wait();
            Require(Toggle() == true, "ripristino a fine call");
            Require(Toggle() == false, "unmute");
            waveInReset(mic); waveInClose(mic);
            Require(WaitFor(() => !State().MicInUse, 5000), "fine uso del microfono non rilevata");
            return "OK [" + string.Join("; ", names) + "]";
        }

        static string Session()
        {
            var got = new List<string>();
            using (new MediaSession(id => { lock (got) got.Add(id); }))
            {
                var manager = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                GlobalSystemMediaTransportControlsSession Mine() => manager.GetSessions()
                    .FirstOrDefault(s => s.SourceAppUserModelId.IndexOf("MuteController", StringComparison.OrdinalIgnoreCase) >= 0);
                Require(WaitFor(() => Mine() != null, 10000), "sessione non registrata");
                // Stesso percorso che Windows usa per i comandi delle cuffie.
                for (int i = 1; i <= 2; i++)
                {
                    Wait(Mine().TryPauseAsync());
                    Require(WaitFor(() => { lock (got) return got.Count >= i; }, 5000), "pressione " + i + " non ricevuta");
                }
            }
            return "OK [" + string.Join(",", got) + "]";
        }

        static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            var task = op.AsTask();
            Require(WaitFor(() => task.IsCompleted, 10000), "timeout");
            return task.Result;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)] struct WaveFormat { public short Tag, Channels; public int Rate, Bytes; public short Align, Bits, Extra; }
        [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
        [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, int id, ref WaveFormat f, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, int flags, IntPtr extra);
    }
}
