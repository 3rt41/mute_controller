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
            Test("controllo chiamate", () =>
            {
                using (var c = new CallControl()) c.Start();
                return "OK [" + string.Join("; ", CallControl.Describe()) + "]";
            });
            Test("sessione", Session);
            Test("app rivale", RivalTest);
            Test("rotella", () =>
            {
                // (ms, volume): campioni ogni 40 ms dopo 1 s di quiete
                int Count(params (int at, float level)[] steps)
                {
                    var g = new VolumeGesture();
                    int hits = 0, i = 0;
                    float level = 0.5f;
                    for (int t = 0; t < 8000; t += 40)
                    {
                        while (i < steps.Length && t >= steps[i].at) level = steps[i++].level;
                        if (g.Feed(level, t)) hits++;
                    }
                    return hits;
                }
                Require(Count((1000, 0.56f), (1300, 0.5f)) == 1, "avanti e indietro");
                Require(Count((1000, 0.44f), (1300, 0.5f)) == 1, "indietro e avanti");
                Require(Count((1000, 0.56f), (1300, 0.5f), (3000, 0.56f), (3400, 0.5f)) == 2, "due gesti");
                Require(Count((1000, 0.56f), (1200, 0.62f), (1400, 0.68f)) == 0, "volume su");
                Require(Count((1000, 0.56f), (1200, 0.62f), (1400, 0.56f)) == 0, "correzione");
                Require(Count((1000, 0.56f), (4000, 0.5f)) == 0, "ritorno lento");
                return "OK";
            });
            Test("registro", () =>
            {
                Log.Write("prima");
                using (var w = new LiveLog())
                {
                    w.Show();
                    Task.Run(() => Log.Write("Pulsante hid:000B:0020:off (HID)")).Wait();
                    var rows = w.Controls.OfType<ListView>().Single().Items;
                    Require(WaitFor(() => rows.Count > 0 && rows[rows.Count - 1].SubItems[2].Text.Contains("RIAGGANCIA"), 3000), "riga non mostrata");
                    Require(rows.Cast<ListViewItem>().Count(r => r.SubItems[2].Text == "prima") == 1, "storico");
                }
                Log.Write("dopo la chiusura");
                return "OK";
            });
            Test("ricerca", () =>
            {
                var modes = Calibration.NewModes();
                Require(Calibration.Best(modes) == null, "nessuna");
                modes[1].Hits = 2; modes[2].Hits = 3; modes[3].Hits = 3;
                Require(Calibration.Best(modes) == modes[2], "migliore");
                using (var c = new Calibration()) { c.Show(); Application.DoEvents(); }
                return "OK";
            });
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
            if (!Microphone.Available) return "SALTATO (nessun microfono)";
            Require(!State().MicInUse, "microfono già in uso: chiudi le call prima del test");
            var mic = new Microphone(names, Settings.Headset);
            Require(WaitFor(() => State().MicInUse, 5000), "uso del microfono non rilevato");
            bool? first = Toggle(), second = Toggle();
            Require(first != null && second == !first, $"toggle: {first} {second}");
            if (second == true) Toggle();
            Require(Toggle() == true && State().MicOff, "mute");
            Task.Run(() => Audio.RestoreMuted()).Wait();
            Require(Toggle() == true, "ripristino a fine call");
            Require(Toggle() == false, "unmute");
            mic.Dispose();
            Require(WaitFor(() => !State().MicInUse, 5000), "fine uso del microfono non rilevata");
            return "OK [" + string.Join("; ", names) + "]";
        }

        static string Session()
        {
            var got = new List<string>();
            string redundant;
            using (new MediaSession(id => { lock (got) got.Add(id); }))
            {
                var manager = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                GlobalSystemMediaTransportControlsSession Mine() => manager.GetSessions()
                    .FirstOrDefault(s => s.SourceAppUserModelId.IndexOf("MuteController", StringComparison.OrdinalIgnoreCase) >= 0);
                Require(WaitFor(() => Mine() != null, 10000), "sessione non registrata");
                var watcher = new SessionWatcher();
                Require(WaitFor(() => { Task.Run(() => watcher.Poll()).Wait(); return watcher.CurrentIsOurs; }, 5000),
                    "pulsanti assegnati a: " + watcher.Current);
                // Un "play" mentre siamo già in riproduzione: è il caso che si perdeva?
                Wait(Mine().TryPlayAsync());
                WaitFor(() => { lock (got) return got.Count > 0; }, 1500);
                lock (got) { redundant = got.Count > 0 ? "consegnato" : "SCARTATO"; got.Clear(); }

                // Pressioni alternate, come quelle delle cuffie: ognuna deve arrivare e aggiornare lo stato.
                for (int i = 1; i <= 6; i++)
                {
                    bool pause = i % 2 == 1;
                    Wait(pause ? Mine().TryPauseAsync() : Mine().TryPlayAsync());
                    Require(WaitFor(() => { lock (got) return got.Count >= i; }, 3000), "pressione " + i + " non ricevuta");
                    var expected = pause ? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused : GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    Require(WaitFor(() => Mine()?.GetPlaybackInfo().PlaybackStatus == expected, 3000), "stato non aggiornato dopo la pressione " + i);
                    Task.Run(() => watcher.Poll()).Wait();
                    Require(watcher.CurrentIsOurs, "controllo perso dopo la pressione " + i);
                }
            }
            return "OK [" + string.Join(",", got) + "] play ridondante: " + redundant;
        }

        /// <summary>Un'altra app che prende i pulsanti: annota quelli che riceve. Finisce quando sparisce il file.</summary>
        public static int Rival(string file)
        {
            using (var s = new MediaSession(id => { try { File.AppendAllText(file, id + " "); } catch (IOException) { } }))
                WaitFor(() => !File.Exists(file), 40000);
            return 0;
        }

        static string RivalTest()
        {
            // Copia con altro nome: per Windows è un'app diversa.
            string dir = Path.Combine(Path.GetTempPath(), "rivale-" + Process.GetCurrentProcess().Id), file = Path.Combine(dir, "ricevuti.txt");
            Directory.CreateDirectory(dir);
            foreach (string f in Directory.GetFiles(AppDomain.CurrentDomain.BaseDirectory, "MuteController.exe*"))
                File.Copy(f, Path.Combine(dir, Path.GetFileName(f).Replace("MuteController", "Rivale")));
            File.WriteAllText(file, "");
            var got = new List<string>();
            var watcher = new SessionWatcher();
            bool Ours() { Task.Run(() => watcher.Poll()).Wait(); return watcher.CurrentIsOurs; }
            string Rivals() { try { return File.ReadAllText(file); } catch (IOException) { return ""; } }
            string inPlace;
            MediaSession Open() => new MediaSession(id => { lock (got) got.Add(id); });
            var mine = Open();
            try
            {
                Require(WaitFor(Ours, 10000), "sessione iniziale: " + watcher.Current);
                Process Launch() => Process.Start(Path.Combine(dir, "Rivale.exe"), "--rival \"" + file + "\"");
                var rival = Launch();
                try
                {
                    // Non sempre Windows li assegna all'ultima arrivata: qui si prepara solo la situazione da provare.
                    int launches = 1;
                    while (!WaitFor(() => !Ours() && watcher.Current != "", 4000))
                    {
                        Require(launches++ < 5, "la rivale non ha preso i pulsanti");
                        rival.Kill();
                        rival.WaitForExit(3000);
                        rival = Launch();
                    }
                    var t = Stopwatch.StartNew();
                    mine.Dispose();
                    mine = Open();
                    Require(WaitFor(Ours, 3000), "pulsanti non ripresi: " + watcher.Current);
                    inPlace = "ripresi in " + t.ElapsedMilliseconds + " ms (rivale avviata " + launches + " volte)";
                    var manager = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                    Wait(manager.GetCurrentSession().TryPauseAsync());
                    Require(WaitFor(() => { lock (got) return got.Contains("pause"); }, 3000), "pressione non arrivata a noi");
                    Require(Rivals() == "", "pressione arrivata alla rivale");
                    string to = Task.Run(() => watcher.Forward("pause")).Result;
                    Require(WaitFor(() => Rivals().Contains("pause"), 3000), "inoltro non arrivato: " + to);
                }
                finally
                {
                    File.Delete(file);
                    if (!rival.WaitForExit(5000)) rival.Kill();
                    rival.WaitForExit(5000);
                    Directory.Delete(dir, true);
                }
            }
            finally { mine.Dispose(); }
            return "OK, pulsanti " + inPlace;
        }

        static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            var task = op.AsTask();
            Require(WaitFor(() => task.IsCompleted, 10000), "timeout");
            return task.Result;
        }

        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, int flags, IntPtr extra);
    }
}
