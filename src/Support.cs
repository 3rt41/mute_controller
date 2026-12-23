using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace MuteController
{
    static class Settings
    {
        public static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MuteController");
        public static string FilePath => Path.Combine(Folder, "settings.ini");
        static readonly string[] DefaultButtons = { "playpause", "play", "pause" };

        public static string Headset = "Buds Pro 2";
        public static bool Sounds = true, Gesture = true, CallSignal = true;
        /// <summary>Azioni originali della rotella, da rimettere nelle cuffie (vuoto = niente da ripristinare).</summary>
        public static string DialSaved = "";
        /// <summary>Azione con cui la pressione arriva al PC (0 = da cercare), avviso con cui arriva e ricerche fatte senza esito.</summary>
        public static int DialPress, DialPush, DialSearches;
        /// <summary>Strada che ha funzionato per il canale cuffie.</summary>
        public static int DialRoad;
        public static HashSet<string> Buttons = new HashSet<string>(DefaultButtons);

        public static void ResetButtons() { Buttons = new HashSet<string>(DefaultButtons); Save(); }

        public static void Load()
        {
            Directory.CreateDirectory(Folder);
            if (!File.Exists(FilePath)) { Save(); return; }
            foreach (string line in File.ReadAllLines(FilePath))
            {
                int eq = line.IndexOf('=');
                if (line.StartsWith("#") || eq < 0) continue;
                string value = line.Substring(eq + 1).Trim();
                switch (line.Substring(0, eq).Trim().ToLowerInvariant())
                {
                    case "headset": Headset = value; break;
                    case "sounds": Sounds = value != "0"; break;
                    case "gesture": Gesture = value != "0"; break;
                    case "dialaction2": int.TryParse(value, out DialPress); break;
                    case "dialpush": int.TryParse(value, out DialPush); break;
                    case "dialtrials": int.TryParse(value, out DialSearches); break;
                    case "dialsaved": DialSaved = value; break;
                    case "dialaction": if (value != "0" && DialSaved == "") DialSaved = "1-1=" + value; break; // fino alla 1.12
                    case "dialroad": if (int.TryParse(value, out int road) && road >= 0 && road < DialLink.Roads) DialRoad = road; break;
                    case "phonemode": CallSignal = value != "0"; break;
                    case "buttons":
                        Buttons = new HashSet<string>(value.Split(',').Select(b => b.Trim()).Where(b => b.Length > 0));
                        break;
                }
            }
        }

        static readonly object Gate = new object();

        public static void Save() { lock (Gate) File.WriteAllLines(FilePath, Lines(), Encoding.UTF8); }

        static string[] Lines() => new[]
        {
            "# Parte del nome Bluetooth delle cuffie (vuoto = funziona con qualsiasi dispositivo)",
            "headset=" + Headset,
            "# Segnale acustico a ogni cambio di stato (1/0)",
            "sounds=" + (Sounds ? "1" : "0"),
            "# Rotella: uno scatto e subito indietro attiva/disattiva il microfono in call (1/0)",
            "gesture=" + (Gesture ? "1" : "0"),
            "# Dichiara la call alle cuffie, per ricevere la pressione in modalità telefono (1/0)",
            "phonemode=" + (CallSignal ? "1" : "0"),
            "# Pulsanti che attivano e disattivano il microfono durante le call",
            "buttons=" + string.Join(",", Buttons),
            "# Usati dall'app per la pressione letta dalle cuffie: non modificare",
            "dialsaved=" + DialSaved,
            "dialroad=" + DialRoad,
            "dialaction2=" + DialPress,
            "dialpush=" + DialPush,
            "dialtrials=" + DialSearches,
        };
    }

    static class Log
    {
        static readonly object Gate = new object();
        public static string FilePath => Path.Combine(Settings.Folder, "log.txt");

        static string lastRepeated;

        /// <summary>Per errori che si ripetono a ogni lettura: scrive solo quando il testo cambia.</summary>
        public static void WriteOnce(string text)
        {
            if (Interlocked.Exchange(ref lastRepeated, text) != text) Write(text);
        }

        static readonly Queue<KeyValuePair<DateTime, string>> Recent = new Queue<KeyValuePair<DateTime, string>>();
        static Action<DateTime, string> listener;

        /// <summary>Inoltra le righe nuove e restituisce quelle già scritte in questa sessione.</summary>
        public static List<KeyValuePair<DateTime, string>> Subscribe(Action<DateTime, string> onLine)
        {
            lock (Gate) { listener += onLine; return Recent.ToList(); }
        }

        public static void Unsubscribe(Action<DateTime, string> onLine) { lock (Gate) listener -= onLine; }

        public static void Write(string text)
        {
            lock (Gate)
            {
                DateTime now = DateTime.Now;
                Recent.Enqueue(new KeyValuePair<DateTime, string>(now, text));
                if (Recent.Count > 1000) Recent.Dequeue();
                listener?.Invoke(now, text);
                try
                {
                    var file = new FileInfo(FilePath);
                    if (file.Exists && file.Length > 500000) file.Delete();
                    File.AppendAllText(FilePath, $"{now:yyyy-MM-dd HH:mm:ss.fff}  {text}{Environment.NewLine}");
                }
                catch (IOException) { } // il log non deve mai fermare l'app
            }
        }
    }

    static class Wav
    {
        /// <summary>WAV mono 16 bit; frequenza 0 = silenzio.</summary>
        public static byte[] Tone(int hz, int ms)
        {
            const int rate = 44100;
            int n = rate * ms / 1000;
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + n * 2);
            w.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16);
            w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(n * 2);
            for (int i = 0; i < n; i++)
            {
                double fade = Math.Min(1, Math.Min(i, n - i) / 400.0);
                w.Write((short)(hz == 0 ? 0 : 6000 * fade * Math.Sin(2 * Math.PI * hz * i / rate)));
            }
            return stream.ToArray();
        }
    }
}
