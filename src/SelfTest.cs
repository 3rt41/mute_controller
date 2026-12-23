using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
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
            Test("canale cuffie", () => DialTest(0x60, 0));
            Test("canale cuffie, altro formato", () => DialTest(0x20, 1));
            Test("livello microfono", DetectorTest);
            Test("lingue", () =>
            {
                string before = L.Choice;
                L.Choose("it"); Require(L.T("sì", "yes") == "sì", "italiano");
                L.Choose("en"); Require(L.T("sì", "yes") == "yes", "inglese");
                L.Choose("auto");
                string used = L.T("italiano", "inglese");
                L.Choose(before);
                return "OK, Windows " + System.Globalization.CultureInfo.CurrentUICulture.Name + ": " + used;
            });
            foreach (string[] words in new[] { new[] { "it", "Pulsante", "PULISCI", "RIAGGANCIA" }, new[] { "en", "Button", "CLEAR", "HANG UP" } })
                Test("registro " + words[0], () =>
                {
                    string before = L.Choice;
                    L.Choose(words[0]);
                    try
                    {
                        string old = "prima " + words[0];
                        Log.Write(old);
                        using (var w = new LiveLog())
                        {
                            w.Show();
                            Task.Run(() => Log.Write(words[1] + " hid:000B:0020:off (HID)")).Wait();
                            var rows = w.Controls.OfType<ListView>().Single().Items;
                            Require(WaitFor(() => rows.Count > 0 && rows[rows.Count - 1].SubItems[2].Text == words[1] + " " + words[3] + " (HID)", 3000), "riga non mostrata");
                            Require(rows[rows.Count - 1].ForeColor == Color.DeepSkyBlue, "colore");
                            Require(rows.Cast<ListViewItem>().Count(r => r.SubItems[2].Text == old) == 1, "storico");
                            Require(w.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().Any(x => x.Text.ToUpperInvariant() == words[2]), "pulsanti");
                        }
                        Log.Write("dopo la chiusura");
                    }
                    finally { L.Choose(before); }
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

        static string DetectorTest()
        {
            Require(CallMute.InputSize == 40, "struttura INPUT");
            var d = new MuteDetector(MuteDetector.StartMs);
            var random = new Random(1);
            long now = 0;
            int Run(int ms, Func<float> level) { int n = 0; for (int i = 0; i < ms; i += 15, now += 15) if (d.Feed(level(), now)) n++; return n; }
            Func<float> voice = () => 0.05f + (float)random.NextDouble() * 0.3f, room = () => 0.00018f + (float)random.NextDouble() * 0.0005f, flat = () => 1f / 32768; // livelli misurati sulle cuffie vere
            Require(Run(3000, flat) == 0, "silenzio prima di aver sentito il microfono");
            Require(Run(3000, voice) == 0 && Run(20000, room) == 0, "stanza silenziosa scambiata per mute");
            Require(Run(120, flat) == 0 && Run(500, voice) == 0, "pausa breve scambiata per mute");
            for (int i = 0; i < 3; i++)
            {
                Require(Run(300, flat) == 1 && d.Muted, "mute non rilevato in tempo");
                Require(Run(2500, flat) == 0 && Run(15, () => 1f) == 0 && Run(2500, flat) == 0, "mute instabile");
                Require(Run(90, voice) == 1 && !d.Muted, "riattivazione non rilevata in tempo");
                Run(2000, voice);
                // Come nel registro vero: spento, residuo debole per mezzo secondo (due volte), poi piatto.
                int changes = Run(300, flat) + Run(500, room) + Run(300, flat) + Run(500, room) + Run(5000, flat);
                Require(changes == 1 && d.Muted, "residuo dopo lo spegnimento scambiato per riattivazione: " + changes);
                Require(Run(300, voice) == 1 && Run(2000, voice) == 0, "riattivazione dopo il residuo");
                // La coda della voce subito dopo lo spegnimento non è una riattivazione.
                Require(Run(300, flat) + Run(250, voice) + Run(5000, flat) == 1 && d.Muted, "coda della voce scambiata per riattivazione");
                Require(Run(1300, room) == 1 && !d.Muted, "riattivazione in silenzio non rilevata");
                Run(2000, voice);
            }
            Require(d.ConfirmMs < MuteDetector.StartMs, "conferma non accorciata");
            // Pause piatte di 600 ms nel parlato: dopo i primi errori non devono più contare, ma il mute vero sì.
            for (int i = 0; i < 8; i++) { Run(600, flat); Run(600, voice); }
            int wrong = 0;
            for (int i = 0; i < 10; i++) wrong += Run(600, flat) + Run(600, voice);
            Require(wrong == 0, "pause scambiate per mute: " + wrong);
            Require(Run(2000, flat) == 1 && d.Muted, "mute non più rilevato");
            return "OK, conferma " + d.ConfirmMs + " ms";
        }

        /// <summary>Cuffie finte su una connessione locale: rispondono come le Buds Pro 2 e "vengono premute".</summary>
        static string DialTest(byte control, int goodRoad)
        {
            Settings.DialRoad = 0;
            Require(DialLink.Crc(System.Text.Encoding.ASCII.GetBytes("123456789")) == 0x4B37, "CRC");
            Require(DialLink.DeviceInfoSize == 560 && DialLink.SearchSize == 40, "strutture Bluetooth: " + DialLink.DeviceInfoSize + " " + DialLink.SearchSize);
            byte slot = 3;
            var table = new System.Collections.Concurrent.ConcurrentDictionary<string, byte> { ["1-1"] = 2, ["1-2"] = 9, ["1-3"] = 8, ["1-7"] = 10, ["1-10"] = 23, ["9-2"] = 3, ["9-3"] = 1 };
            string Dump() => string.Join(" ", table.Where(t => t.Value != 1).OrderBy(t => t.Key).Select(t => t.Key + "=" + t.Value));
            string original = Dump();
            var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            server.Start();
            Task.Run(() =>
            {
                using (var s = server.AcceptTcpClient().GetStream())
                {
                    var buffer = new List<byte>();
                    var chunk = new byte[256];
                    byte op = 0;
                    for (int n; (n = s.Read(chunk, 0, chunk.Length)) > 0;)
                    {
                        buffer.AddRange(chunk.Take(n));
                        byte format = chunk[1];
                        while (DialLink.Decode(buffer, out int command, out byte[] p))
                        {
                            if (format != control) continue; // muto, come le cuffie con un formato che non riconoscono
                            byte[] answer = { 0 };
                            if (command == 0xC018) answer = new byte[] { (byte)(table.Count + 1), 2, 1, 2, 9 }.Concat(table.SelectMany(t => new byte[] { 4 }.Concat(t.Key.Split('-').Select(byte.Parse)).Concat(new[] { t.Value }))).ToArray();
                            else if (command == 0xF003 && p[1] == 4) { table[p[2] + "-" + p[3]] = p[4]; slot = table["9-2"]; }
                            byte[] f = new byte[] { 0x00, 0x55, 0x13 }.Concat(DialLink.Encode(command & 0x7FFF, answer, op++, control)).ToArray(); // con disturbi
                            if (control == 0x20) f = f.Take(f.Length - 2).ToArray(); // senza CRC
                            s.Write(f, 0, 6);
                            s.Flush();
                            Thread.Sleep(2);
                            s.Write(f, 6, f.Length - 6);
                        }
                    }
                }
            });
            using (var link = new DialLink(road => road != goodRoad ? throw new IOException("strada chiusa") : new System.Net.Sockets.TcpClient("127.0.0.1", ((System.Net.IPEndPoint)server.LocalEndpoint).Port).GetStream()))
            {
                Require(WaitFor(() => link.Connected, 9000), "collegamento");
                Require(Dump() == original, "azione cambiata fuori dalla call");
                link.Active = true;
                Require(WaitFor(() => link.InternalMute && slot == 25, 5000), "doppia pressione non assegnata");
                link.Active = false;
                Require(WaitFor(() => Dump() == original && !link.InternalMute, 3000), "azione non ripristinata a fine call");
                link.Active = true;
                Require(WaitFor(() => link.InternalMute && slot == 25, 5000), "seconda call");
            }
            Require(Dump() == original, "azione non ripristinata alla chiusura");
            server.Stop();
            return "OK";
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
