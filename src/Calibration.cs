using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MuteController
{
    /// <summary>
    /// Prova ogni modalità di ascolto a microfono aperto, chiedendo pressioni a tempo, e imposta
    /// quella in cui la rotella viene ricevuta.
    /// </summary>
    sealed class Calibration : Form
    {
        public sealed class Mode
        {
            public readonly bool Session, Call;
            public int Hits;
            public readonly Dictionary<string, int> Buttons = new Dictionary<string, int>();
            public Mode(bool session, bool call) { Session = session; Call = call; }
        }

        const int Prompts = 3;
        readonly int settleMs, promptMs;
        readonly Label text = new Label { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 15), TextAlign = ContentAlignment.MiddleCenter, Padding = new Padding(16) };
        readonly Button button = new Button { Dock = DockStyle.Bottom, Height = 48, Text = "Inizia", Font = new Font("Segoe UI", 12) };
        readonly SessionWatcher sessions = new SessionWatcher();
        readonly HashSet<string> received = new HashSet<string>();
        bool listening, closed;

        /// <summary>Modalità in prova: l'app vi si adegua.</summary>
        public Mode Current { get; private set; } = new Mode(false, false);
        public event Action ModeChanged;

        public Calibration(int settleMs = 3500, int promptMs = 2600)
        {
            this.settleMs = settleMs;
            this.promptMs = promptMs;
            Text = "Mute Controller - Trova la pressione";
            ClientSize = new Size(600, 340);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Controls.Add(text);
            Controls.Add(button);
            text.Text = "Tieni il case in mano, con le cuffie connesse.\n\nQuando compare PREMI ORA, premi la rotella UNA volta.\n\nDura circa 50 secondi. L'app trova da sola come ricevere la pressione.";
            button.Click += async (s, e) => await Run();
            FormClosed += (s, e) => closed = true;
        }

        public void OnButton(string id, string source)
        {
            if (!listening || id == "volume") return;
            received.Add(id);
            Log.Write($"Ricerca: ricevuto {id} ({source})");
        }

        public static List<Mode> NewModes() => new List<Mode> { new Mode(true, true), new Mode(true, false), new Mode(false, true), new Mode(false, false) };

        /// <summary>La modalità con più pressioni ricevute; a parità la prima. Null se nessuna ne ha ricevute.</summary>
        public static Mode Best(List<Mode> modes) => modes.Where(m => m.Hits > 0).OrderByDescending(m => m.Hits).FirstOrDefault();

        public async Task Run()
        {
            button.Enabled = false;
            var modes = NewModes();
            string elsewhere = null;
            try
            {
                // Come in una vera call: la sessione è già aperta quando si accende il microfono.
                Current = modes[0];
                ModeChanged?.Invoke();
                await Task.Delay(settleMs / 2);
                using (new Microphone(await Task.Run(() => Audio.DeviceNames()), Settings.Headset))
                    for (int i = 0; i < modes.Count && !closed; i++)
                    {
                        Current = modes[i];
                        ModeChanged?.Invoke();
                        Log.Write($"Ricerca: prova {i + 1}, sessione {(Current.Session ? "sì" : "no")}, call dichiarata {(Current.Call ? "sì" : "no")}");
                        Show($"Prova {i + 1} di {modes.Count}\n\nAspetta, non premere…", Color.DimGray);
                        await Task.Delay(settleMs);
                        await Task.Run(() => sessions.Poll());
                        for (int p = 1; p <= Prompts && !closed; p++)
                        {
                            received.Clear();
                            listening = true;
                            Show($"Prova {i + 1} di {modes.Count}  ({p}/{Prompts})\n\nPREMI ORA", Color.SeaGreen);
                            await Task.Delay(promptMs * 2 / 5);
                            Show($"Prova {i + 1} di {modes.Count}  ({p}/{Prompts})\n\n…", Color.DimGray);
                            await Task.Delay(promptMs * 3 / 5);
                            listening = false;
                            if (received.Count > 0) Current.Hits++;
                            foreach (string id in received) { Current.Buttons.TryGetValue(id, out int n); Current.Buttons[id] = n + 1; }
                            foreach (string change in await Task.Run(() => sessions.Poll())) { elsewhere = change; Log.Write("Ricerca: altra app " + change); }
                        }
                    }
                if (!closed) Finish(modes, elsewhere);
            }
            catch (Exception e)
            {
                Log.Write("Ricerca non riuscita: " + e);
                Show("Ricerca non riuscita:\n" + e.Message, Color.DarkOrange);
            }
            finally { listening = false; Current = new Mode(false, false); ModeChanged?.Invoke(); }
            if (closed) return;
            button.Text = "Ripeti";
            button.Enabled = true;
        }

        void Finish(List<Mode> modes, string elsewhere)
        {
            string code = string.Join("-", modes.Select(m => m.Hits));
            var best = Best(modes);
            if (best == null)
            {
                Log.Write("Ricerca, risultato " + code + ": nessuna pressione");
                Show(elsewhere != null
                    ? "La pressione la riceve un'altra app:\n" + elsewhere + "\n\nChiudila e ripeti.  Codice: " + code
                    : "Nessuna pressione è arrivata al PC.\n\nCon il microfono attivo le cuffie non la inviano: usa lo scatto avanti e indietro.\n\nCodice: " + code, Color.Firebrick);
                return;
            }
            Apply(best);
            Log.Write($"Ricerca, risultato {code}: sessione {best.Session}, call {best.Call}, pulsanti {string.Join(",", best.Buttons.Keys)}");
            Show($"TROVATA: {best.Hits} pressioni ricevute su {Prompts}.\n\nImpostazione salvata: chiudi questa finestra e prova in call.\n\nCodice: {code}", Color.SeaGreen);
        }

        public static void Apply(Mode best)
        {
            Settings.Media = best.Session;
            Settings.CallSignal = best.Call;
            Settings.PressSeen = true;
            // Un pulsante insolito vale solo se si è ripetuto; quelli telefonici li gestisce già l'app.
            foreach (var b in best.Buttons)
                if (b.Value >= 2 && !b.Key.StartsWith("hid:000B")) Settings.Buttons.Add(b.Key);
            Settings.Save();
        }

        void Show(string message, Color color)
        {
            if (closed) return;
            text.Text = message;
            text.BackColor = color;
            text.ForeColor = Color.White;
        }
    }

    /// <summary>Tiene aperto il microfono delle cuffie (o quello predefinito), senza conservare l'audio.</summary>
    sealed class Microphone : IDisposable
    {
        readonly IntPtr handle;
        public string Description { get; } = "predefinito";

        public Microphone(List<string> deviceNames, string headset)
        {
            int device = -1;
            for (int i = 0; i < waveInGetNumDevs(); i++)
            {
                if (waveInGetDevCaps((IntPtr)i, out Caps caps, Marshal.SizeOf(typeof(Caps))) != 0 || caps.Name.Length == 0) continue;
                // winmm tronca i nomi a 31 caratteri: confronto con quelli completi.
                string full = deviceNames.FirstOrDefault(n => n.StartsWith(caps.Name, StringComparison.Ordinal));
                if (headset.Length == 0 || full == null || full.IndexOf(headset, StringComparison.OrdinalIgnoreCase) < 0) continue;
                device = i;
                Description = full;
            }
            var format = new WaveFormat { Tag = 1, Channels = 1, Rate = 16000, Bytes = 32000, Align = 2, Bits = 16 };
            int result = waveInOpen(out handle, device, ref format, IntPtr.Zero, IntPtr.Zero, 0);
            if (result != 0) throw new InvalidOperationException("Impossibile aprire il microfono (codice " + result + ").");
            waveInStart(handle);
        }

        public static bool Available => waveInGetNumDevs() > 0;

        public void Dispose() { waveInReset(handle); waveInClose(handle); }

        [StructLayout(LayoutKind.Sequential, Pack = 2)] struct WaveFormat { public short Tag, Channels; public int Rate, Bytes; public short Align, Bits, Extra; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        struct Caps
        {
            public short Manufacturer, Product; public int Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            public int Formats; public short Channels, Reserved;
        }
        [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
        [DllImport("winmm.dll", EntryPoint = "waveInGetDevCapsW", CharSet = CharSet.Unicode)] static extern int waveInGetDevCaps(IntPtr id, out Caps caps, int size);
        [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, int id, ref WaveFormat f, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);
    }
}
