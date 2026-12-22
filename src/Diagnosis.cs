using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MuteController
{
    /// <summary>Procedura guidata: stabilisce se e dove si perde la pressione della rotella.</summary>
    sealed class Diagnosis : Form
    {
        readonly Label text = new Label { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 12), Padding = new Padding(16) };
        readonly Button button = new Button { Dock = DockStyle.Bottom, Height = 44, Text = "Inizia", Font = new Font("Segoe UI", 11) };
        readonly StringBuilder report = new StringBuilder();
        readonly SessionWatcher sessions = new SessionWatcher();
        readonly HashSet<string> seen = new HashSet<string>();
        bool listening;

        /// <summary>Prova 2 in corso: l'app segnala la call alle cuffie come farebbe davvero.</summary>
        public bool MicrophoneOpen { get; private set; }
        public event Action MicrophoneChanged;
        int presses, elsewhere;

        public Diagnosis()
        {
            Text = "Mute Controller - Diagnosi rotella";
            ClientSize = new Size(560, 330);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Controls.Add(text);
            Controls.Add(button);
            text.Text = "Chiudi le call e lascia le cuffie connesse, indossate e con il case a portata di mano.\n\n" +
                "Sono due prove da 15 secondi: ti dirò quando premere la rotella.";
            button.Click += async (s, e) => await RunAll();
        }

        /// <summary>Riceve ogni pulsante visto dall'app mentre la finestra è aperta.</summary>
        public void OnButton(string id, string source)
        {
            if (!listening) return;
            Note($"pulsante {id} ({source})");
            if (id != "volume") presses++;
        }

        void Note(string line)
        {
            report.AppendLine($"  {DateTime.Now:HH:mm:ss.f} {line}");
            Log.Write("Diagnosi: " + line);
        }

        async Task RunAll()
        {
            button.Enabled = false;
            report.Clear();
            report.AppendLine($"Mute Controller {Application.ProductVersion} - {Environment.OSVersion.Version}");
            try
            {
                foreach (string d in await Task.Run(() => Audio.HeadsetLevels(Settings.Headset))) report.AppendLine("Cuffie: " + d);

                foreach (string d in await Task.Run(() => CallControl.Describe())) report.AppendLine("Controllo chiamate: " + d);

                var idle = await Phase("PROVA 1 di 2 - senza microfono");
                (int own, int other) call;
                string mic;
                using (var recording = new Microphone(await Task.Run(() => Audio.DeviceNames()), Settings.Headset))
                {
                    mic = recording.Description;
                    report.AppendLine("Microfono aperto: " + mic);
                    await Task.Delay(1500); // passaggio delle cuffie alla modalità chiamata
                    try
                    {
                        SetMicrophoneOpen(true);
                        await Task.Delay(2000);
                        foreach (string d in await Task.Run(() => CallControl.Describe())) report.AppendLine("Controllo chiamate in call: " + d);
                        call = await Phase("PROVA 2 di 2 - con il microfono aperto, come in call");
                    }
                    finally { SetMicrophoneOpen(false); }
                }
                string verdict = Verdict(idle, call);
                report.AppendLine("Esito: " + verdict);
                Log.Write("Diagnosi, esito: " + verdict);
                bool copied = true;
                try { Clipboard.SetText(report.ToString()); } catch (ExternalException) { copied = false; }
                text.Text = verdict + "\n\n" + (copied
                    ? "Il rapporto completo è negli appunti: incollalo con Ctrl+V dove ti serve."
                    : "Il rapporto completo è nel registro eventi.");
            }
            catch (Exception e)
            {
                Log.Write("Diagnosi non riuscita: " + e);
                text.Text = "Diagnosi non riuscita: " + e.Message;
            }
            button.Text = "Ripeti";
            button.Enabled = true;
        }

        void SetMicrophoneOpen(bool open) { MicrophoneOpen = open; MicrophoneChanged?.Invoke(); }

        async Task<(int own, int other)> Phase(string title)
        {
            report.AppendLine(title);
            presses = elsewhere = 0;
            seen.Clear();
            List<string> levels = await Task.Run(() => Audio.HeadsetLevels(Settings.Headset));
            await Task.Run(() => sessions.Poll());
            listening = true;
            try
            {
                for (int left = 60; left > 0; left--)
                {
                    text.Text = $"{title}\n\nOra PREMI la rotella 3 volte, a un paio di secondi l'una dall'altra.\n" +
                        $"Poi ruotala di uno scatto.\n\nPressioni ricevute: {presses}\n\nAncora {(left + 3) / 4} secondi";
                    await Task.Delay(250);
                    foreach (string change in await Task.Run(() => sessions.Poll())) { elsewhere++; Note("altra app " + change); }
                    if (seen.Add(sessions.Current)) Note("controllo multimediale a: " + (sessions.Current == "" ? "nessuno" : sessions.Current));
                    var now = await Task.Run(() => Audio.HeadsetLevels(Settings.Headset));
                    foreach (string l in now.Except(levels)) Note("cuffie: " + l);
                    levels = now;
                }
            }
            finally { listening = false; }
            return (presses, elsewhere);
        }

        public static string Verdict((int own, int other) idle, (int own, int other) call)
        {
            if (call.own > 0)
                return "La pressione arriva all'app anche con il microfono aperto: la rotella può comandare il microfono.";
            if (call.other > 0 || (idle.own == 0 && idle.other > 0))
                return "La pressione arriva al PC, ma la riceve un'altra app.";
            if (idle.own > 0)
                return "La rotella funziona, ma le cuffie smettono di inviare la pressione quando il microfono è in uso. " +
                    "In call usa la rotazione: uno scatto avanti e subito uno indietro.";
            return "Al PC non arriva nessuna pressione, nemmeno fuori dalle call. Controlla in Nothing X che la pressione singola " +
                "della Smart Dial sia impostata su Play/Pausa, poi ripeti.";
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
