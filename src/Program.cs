using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MuteController
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Settings.Load();
            if (args.Length == 2 && args[0] == "--selftest") return SelfTest.Run(args[1]);
            if (args.Length == 2 && args[0] == "--rival") return SelfTest.Rival(args[1]);
            if (args.Length == 1 && args[0] == "--quit") return QuitRunning();
            using (new Mutex(true, "MuteController.SingleInstance", out bool first))
            {
                if (!first)
                {
                    // Già attivo: la copia in esecuzione mostra il registro, questa finisce subito.
                    if (EventWaitHandle.TryOpenExisting(ShowEvent, out var show)) using (show) show.Set();
                    return 0;
                }
                Application.EnableVisualStyles();
                using (var app = new TrayApp()) Application.Run(app);
                return 0;
            }
        }

        public const string QuitEvent = "MuteController.Quit", ShowEvent = "MuteController.Show";

        /// <summary>
        /// Usato dall'installer: chiude l'app in modo pulito (il microfono torna attivo)
        /// e attende che termini. 0 = nessuna istanza ancora in esecuzione.
        /// </summary>
        static int QuitRunning()
        {
            if (!EventWaitHandle.TryOpenExisting(QuitEvent, out var quit)) return 0;
            var self = Process.GetCurrentProcess();
            var others = Process.GetProcessesByName(self.ProcessName)
                .Where(p => p.Id != self.Id && p.SessionId == self.SessionId).ToList();
            using (quit) quit.Set();
            foreach (var p in others.Where(p => !p.WaitForExit(10000)))
            {
                Log.Write("Istanza bloccata, terminata: " + p.Id);
                p.Kill();
            }
            return others.All(p => p.WaitForExit(3000)) ? 0 : 1;
        }
    }

    sealed class TrayApp : ApplicationContext
    {
        const string SessionSource = "sessione multimediale";
        const int DebounceMs = 350;           // la stessa pressione può arrivare da più canali
        const int CallEndGraceMs = 10000;     // cambio cuffie o breve riapertura del mic: la call non è finita
        const string OffHook = "hid:000B:0020", OnHook = "hid:000B:0020:off";
        const int CallStartMs = 3000;         // entrando in call anche l'app di call può sganciare
        const int EchoMs = 400;               // reazioni immediate alla nostra segnalazione, non pressioni
        const int OffHookEchoMs = 1500;       // lo sgancio di conferma arriva dopo: contarlo annullerebbe la pressione
        const int IdleMs = 300000;            // PC inutilizzato: l'audio silenzioso non deve impedire la sospensione
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        readonly Control ui = new Control();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly Icon idleIcon = Dot(Color.Gray), liveIcon = Dot(Color.LimeGreen), mutedIcon = Dot(Color.Red);
        readonly ToolStripMenuItem status = new ToolStripMenuItem { Enabled = false };
        readonly Osd osd = new Osd();
        readonly KeyboardHook keyboard;
        readonly RawButtons raw;
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly System.Windows.Forms.Timer learnTimeout = new System.Windows.Forms.Timer { Interval = 20000 };

        readonly EventWaitHandle quit = new EventWaitHandle(false, EventResetMode.AutoReset, Program.QuitEvent);
        readonly EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEvent);
        readonly RegisteredWaitHandle quitWait, showWait;

        readonly SessionWatcher watcher = new SessionWatcher();
        MediaSession session;
        VolumeWatcher volume;
        CallControl call;
        long echoUntil, offHookEchoUntil;
        Calibration calibration;
        LiveLog live;
        int reclaims, micChanges, gestures;
        long lastReclaim, sessionRetryAt;
        string lastOwner;
        AudioState audio = new AudioState();
        bool polling, inCall, muted, learning, pressed, enabled = true;
        readonly Stopwatch clock = Stopwatch.StartNew();
        long lastPress = -DebounceMs, lastMicUse;

        bool Armed => enabled && inCall && audio.HeadsetConnected;

        public TrayApp()
        {
            ui.CreateControl();
            _ = ui.Handle;
            keyboard = new KeyboardHook(id => OnButton(id, "tastiera"));
            raw = new RawButtons(id => OnButton(id, "HID"));

            var callItem = Check("Pressione in modalità telefono (sperimentale)", Settings.CallSignal, v => { Settings.CallSignal = v; Settings.Save(); Refresh(); });
            var menu = new ContextMenuStrip();
            menu.Opening += (s, e) => callItem.Checked = Settings.CallSignal; // può averlo cambiato la ricerca
            menu.Items.Add(status);
            menu.Items.Add("Registro in tempo reale", null, (s, e) => ShowLive());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Check("Attivo", enabled, v => { enabled = v; if (!v) EndMute(); Refresh(); }));
            menu.Items.Add(Check("Segnale acustico", Settings.Sounds, v => { Settings.Sounds = v; Settings.Save(); }));
            menu.Items.Add(Check("Rotella: scatto avanti e indietro", Settings.Gesture, v => { Settings.Gesture = v; Settings.Save(); Refresh(); }));
            menu.Items.Add(callItem);
            menu.Items.Add(Check("Avvia con Windows", AutoStart, v => AutoStart = v));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Trova la pressione…", null, (s, e) => Calibrate());
            menu.Items.Add("Impara pulsante…", null, (s, e) => StartLearning());
            menu.Items.Add("Ripristina pulsanti predefiniti", null, (s, e) => Settings.ResetButtons());
            menu.Items.Add("Apri impostazioni (riavvia dopo la modifica)", null, (s, e) => Open(Settings.FilePath));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Esci", null, (s, e) => ExitThread());
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += (s, e) => ShowLive();

            quitWait = ThreadPool.RegisterWaitForSingleObject(quit, (s, t) => ui.BeginInvoke((Action)ExitThread), null, -1, true);
            showWait = ThreadPool.RegisterWaitForSingleObject(show, (s, t) => ui.BeginInvoke((Action)ShowLive), null, -1, false);

            learnTimeout.Tick += (s, e) => { StopLearning(); osd.Say("Nessun pulsante ricevuto", Color.DimGray); };
            poll.Tick += (s, e) => Poll();
            poll.Start();
            Log.Write("Avvio. Cuffie cercate: \"" + Settings.Headset + "\"");
            Refresh();
            tray.Visible = true;
            Poll();
        }

        async void Poll()
        {
            if (polling) return;
            polling = true;
            try
            {
                int changesBefore = micChanges;
                var next = await Task.Run(() => Audio.GetState(Settings.Headset));
                if (next.HeadsetConnected != audio.HeadsetConnected)
                    Log.Write(next.HeadsetConnected ? "Cuffie connesse" : "Cuffie non connesse");
                audio = next;
                if (next.MicInUse)
                {
                    lastMicUse = clock.ElapsedMilliseconds;
                    if (!inCall) { inCall = true; reclaims = gestures = 0; pressed = false; lastOwner = null; Log.Write("Microfono in uso: call iniziata"); }
                }
                else if (inCall && clock.ElapsedMilliseconds - lastMicUse > CallEndGraceMs)
                {
                    inCall = false;
                    Log.Write("Call finita");
                    EndMute();
                    TryOtherMode();
                }
                // Cambio non nostro (mute nativo delle cuffie, impostazioni di Windows): va mostrato lo stesso.
                if (Armed && next.MicInUse && changesBefore == micChanges && next.MicOff != muted)
                {
                    muted = next.MicOff;
                    Log.Write("Cambio dall'esterno: microfono " + (muted ? "DISATTIVATO" : "ATTIVATO"));
                    Announce();
                }
                Refresh();
                if (session != null && calibration == null) await KeepControl();
            }
            catch (Exception e) { Log.WriteOnce("Lettura audio: " + e.Message); }
            finally { polling = false; }
        }

        /// <summary>
        /// In call è stato usato lo scatto e non è mai arrivata una pressione: la prossima call prova l'altra
        /// modalità (call dichiarata o no). Si ferma alla prima pressione ricevuta.
        /// </summary>
        void TryOtherMode()
        {
            if (pressed || gestures == 0 || Settings.PressSeen) return;
            Settings.CallSignal = !Settings.CallSignal;
            Settings.Save();
            Log.Write("Nessuna pressione ricevuta in questa call: la prossima userà la modalità telefono " + (Settings.CallSignal ? "accesa" : "spenta"));
        }

        /// <summary>
        /// I pulsanti Bluetooth arrivano solo alla sessione "corrente". Se un'altra app
        /// (browser, app di call) la prende durante la call, la nostra la riprende. Fuori dalle call no.
        /// </summary>
        async Task KeepControl()
        {
            foreach (string change in await Task.Run(() => watcher.Poll())) Log.Write("Altra app: " + change);
            if (session == null || !Armed) return;
            if (watcher.Current != lastOwner)
            {
                lastOwner = watcher.Current;
                Log.Write("Pulsanti multimediali assegnati a: " + (lastOwner == "" ? "nessuno" : lastOwner));
            }
            // Windows può impiegare 2 secondi ad assegnare i pulsanti alla sessione riaperta: riaprirla prima
            // annullerebbe il tentativo. Dopo 5 tentativi si rallenta, senza rinunciare per tutta la call.
            if (watcher.CurrentIsOurs || (reclaims > 0 && clock.ElapsedMilliseconds - lastReclaim < (reclaims < 5 ? 3000 : 10000))) return;
            reclaims++;
            lastReclaim = clock.ElapsedMilliseconds;
            // Riaprirla li riprende sempre; pausa e ripresa sulla stessa sessione solo a volte (misurato su Windows).
            session.Dispose();
            session = null;
            Refresh();
        }

        async void Forward(string id)
        {
            try { Log.Write("Fuori call, passato a: " + (await Task.Run(() => watcher.Forward(id)) ?? "nessun player")); }
            catch (Exception e) { Log.Write("Inoltro al player: " + e.Message); }
        }

        void ShowLive()
        {
            if (live != null) { live.WindowState = FormWindowState.Normal; live.Activate(); return; }
            live = new LiveLog();
            live.FormClosed += (s, e) => live = null;
            live.Show();
            Refresh();
        }

        void Calibrate()
        {
            if (calibration != null) { calibration.Activate(); return; }
            calibration = new Calibration();
            calibration.ModeChanged += Refresh;
            calibration.FormClosed += (s, e) => { calibration = null; Refresh(); };
            Refresh();
            calibration.Show();
        }

        /// <summary>Sul thread UI. True = il tasto è nostro e non va passato alle altre app.</summary>
        bool OnButton(string id, string source)
        {
            // Pagina telephony: le pressioni possono arrivare alternate, sgancio e riaggancio; valgono entrambe.
            bool phone = call != null && call.Found &&
                (id == OffHook || id == OnHook || id == "hid:000B:0021" || id == "hid:000B:002F");
            if (phone && IsEcho(id))
            {
                Task.Run(() => Log.Write("Risposta delle cuffie alla segnalazione: " + id));
                return false;
            }
            if (phone && id == OnHook) RenewCall(); // dopo lo sgancio la call risulta già aperta
            if (calibration != null)
            {
                ui.BeginInvoke((Action)(() => calibration?.OnButton(id, source)));
                return id != "volume";
            }
            if (id == "volume") return false;
            bool ours = learning || (Armed && (phone || Settings.Buttons.Contains(id)));
            // Il log su disco non deve rallentare l'hook di tastiera.
            Task.Run(() => Log.Write($"Pulsante {id} ({source}){(ours ? "" : " ignorato")}"));
            if (!ours)
            {
                if (source == SessionSource && !inCall) Forward(id);
                return false;
            }

            long now = clock.ElapsedMilliseconds;
            bool repeat = now - lastPress < DebounceMs;
            lastPress = now;
            if (Armed)
            {
                pressed = true;
                if (!Settings.PressSeen && source != "tastiera") { Settings.PressSeen = true; Task.Run(() => Settings.Save()); }
            }
            if (repeat) return true;
            // Rimandato: l'hook deve rispondere subito.
            if (learning) ui.BeginInvoke((Action)(() => Learned(id)));
            else ui.BeginInvoke((Action)Toggle);
            return true;
        }

        bool IsEcho(string id)
        {
            long now = clock.ElapsedMilliseconds;
            if (now < echoUntil)
            {
                if (id == OffHook) offHookEchoUntil = 0; // conferma già arrivata
                return true;
            }
            if (id != OffHook || now >= offHookEchoUntil) return false;
            offHookEchoUntil = 0;
            return true;
        }

        void ExpectEcho(int ms)
        {
            echoUntil = clock.ElapsedMilliseconds + ms;
            offHookEchoUntil = Math.Max(echoUntil, clock.ElapsedMilliseconds + OffHookEchoMs);
        }

        async void RenewCall()
        {
            var current = call;
            ExpectEcho(EchoMs);
            try { await Task.Run(() => current.Renew()); }
            catch (Exception e) { Log.Write("Segnalazione call: " + e.Message); }
        }

        async void StartCall(CallControl control)
        {
            ExpectEcho(CallStartMs);
            try { await Task.Run(() => control.Start()); }
            catch (Exception e) { Log.Write("Segnalazione call: " + e.Message); }
        }

        void OnGesture()
        {
            if (!Armed || calibration != null) return;
            Log.Write("Rotella: scatto avanti e indietro");
            long now = clock.ElapsedMilliseconds;
            if (now - lastPress < DebounceMs) return;
            lastPress = now;
            gestures++;
            Toggle();
        }

        async void Toggle()
        {
            micChanges++;
            try
            {
                bool? result = await Task.Run(() => Audio.ToggleMute());
                if (result == null) { osd.Say("Nessun microfono trovato", Color.DimGray); return; }
                micChanges++;
                muted = result.Value;
                Log.Write(muted ? "Microfono DISATTIVATO" : "Microfono ATTIVATO");
                Announce();
                Refresh();
            }
            catch (Exception e)
            {
                Log.Write("Cambio stato del microfono non riuscito: " + e);
                osd.Say("Microfono: cambio NON riuscito", Color.DarkOrange);
            }
        }

        void Announce()
        {
            osd.Say(muted ? "Microfono DISATTIVATO" : "Microfono ATTIVATO", muted ? Color.Firebrick : Color.SeaGreen);
            if (Settings.Sounds) new SoundPlayer(new MemoryStream(Wav.Tone(muted ? 330 : 660, 130))).Play();
        }

        async void EndMute()
        {
            micChanges++;
            muted = false;
            try { await Task.Run(() => Audio.RestoreMuted()); }
            catch (Exception e) { Log.Write("Ripristino microfono: " + e.Message); }
        }

        void StartLearning()
        {
            learning = true;
            learnTimeout.Stop(); learnTimeout.Start();
            Refresh();
            osd.Say("Premi ora la rotella…", Color.SteelBlue, 20000);
        }

        void Learned(string id)
        {
            if (!learning) return;
            Settings.Buttons.Add(id);
            Settings.Save();
            StopLearning();
            Log.Write("Pulsante imparato: " + id);
            osd.Say("Pulsante imparato: " + id, Color.SteelBlue, 3000);
        }

        void StopLearning() { learning = false; learnTimeout.Stop(); Refresh(); }

        void Refresh()
        {
            bool wantSession = calibration != null ? calibration.Current.Session : learning || (enabled && audio.HeadsetConnected && Settings.Media && (inCall || IdleTime() < IdleMs));
            if (wantSession && session == null && clock.ElapsedMilliseconds >= sessionRetryAt)
            {
                try { session = new MediaSession(id => ui.BeginInvoke((Action)(() => OnButton(id, SessionSource)))); }
                catch (Exception e) { sessionRetryAt = clock.ElapsedMilliseconds + 5000; Log.WriteOnce("Sessione multimediale non disponibile: " + e); }
            }
            else if (!wantSession && session != null)
            {
                session.Dispose();
                session = null;
            }

            bool wantVolume = Armed && Settings.Gesture;
            if (wantVolume && volume == null)
                volume = new VolumeWatcher(Settings.Headset, () => ui.BeginInvoke((Action)OnGesture));
            else if (!wantVolume && volume != null) { volume.Dispose(); volume = null; }

            bool wantCall = calibration != null ? calibration.Current.Call : Armed && Settings.CallSignal;
            if (wantCall && call == null) StartCall(call = new CallControl());
            else if (!wantCall && call != null)
            {
                var old = call;
                call = null;
                Task.Run(() => old.Dispose());
            }

            tray.Icon = !Armed ? idleIcon : muted ? mutedIcon : liveIcon;
            status.Text = !enabled ? "Disattivato"
                : !audio.HeadsetConnected ? "Cuffie \"" + Settings.Headset + "\" non connesse"
                : !inCall ? "In attesa di una call"
                : muted ? "In call: microfono DISATTIVATO" : "In call: microfono attivo";
            live?.ShowState(status.Text, !Armed ? Color.DimGray : muted ? Color.Firebrick : Color.SeaGreen);
            string tip = "Mute Controller - " + status.Text;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        static long IdleTime()
        {
            var info = new LastInput { Size = 8 };
            return GetLastInputInfo(ref info) ? unchecked((uint)Environment.TickCount - info.Time) : 0;
        }

        struct LastInput { public int Size; public uint Time; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);

        static ToolStripMenuItem Check(string text, bool value, Action<bool> changed)
        {
            var item = new ToolStripMenuItem(text) { CheckOnClick = true, Checked = value };
            item.CheckedChanged += (s, e) => changed(item.Checked);
            return item;
        }

        static bool AutoStart
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k?.GetValue("MuteController") != null; }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (value) k.SetValue("MuteController", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("MuteController", false);
            }
        }

        static void Open(string path) => Process.Start("notepad.exe", "\"" + path + "\"");

        static Icon Dot(Color color)
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                using (var brush = new SolidBrush(color))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.FillEllipse(brush, 2, 2, 28, 28);
                    g.FillEllipse(Brushes.White, 12, 6, 8, 14);
                    g.FillRectangle(Brushes.White, 15, 20, 2, 5);
                    g.FillRectangle(Brushes.White, 11, 24, 10, 2);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        protected override void ExitThreadCore()
        {
            poll.Stop();
            tray.Visible = false;
            keyboard.Dispose();
            raw.Dispose();
            session?.Dispose();
            volume?.Dispose();
            call?.Dispose();
            // Mai lasciare il microfono muto senza l'app che lo segnala.
            try { Task.Run(() => Audio.RestoreMuted()).Wait(3000); }
            catch (AggregateException e) { Log.Write("Ripristino microfono: " + e.InnerException?.Message); }
            base.ExitThreadCore();
        }
    }

    /// <summary>Avviso a schermo che non ruba il focus né i clic alla call.</summary>
    sealed class Osd : Form
    {
        readonly Label label = new Label { Dock = DockStyle.Fill, ForeColor = Color.White, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 14, FontStyle.Bold) };
        readonly System.Windows.Forms.Timer hide = new System.Windows.Forms.Timer();

        public Osd()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(340, 60);
            Opacity = 0.92;
            Controls.Add(label);
            hide.Tick += (s, e) => { hide.Stop(); Hide(); };
        }

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            // TOPMOST | TRANSPARENT (ai clic) | TOOLWINDOW | NOACTIVATE
            get { var p = base.CreateParams; p.ExStyle |= 0x8 | 0x20 | 0x80 | 0x08000000; return p; }
        }

        public void Say(string text, Color color, int ms = 1300)
        {
            label.Text = text;
            BackColor = color;
            var area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Bottom - Height - 60);
            hide.Stop();
            hide.Interval = ms;
            Show();
            hide.Start();
        }
    }
}
