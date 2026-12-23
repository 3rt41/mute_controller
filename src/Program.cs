using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Media;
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
                Log.Write(L.T("Istanza bloccata, terminata: ", "Stuck instance, terminated: ") + p.Id);
                p.Kill();
            }
            return others.All(p => p.WaitForExit(3000)) ? 0 : 1;
        }
    }

    sealed class TrayApp : ApplicationContext
    {
        const int DebounceMs = 350;           // la stessa pressione può arrivare da più canali
        const int CallEndGraceMs = 10000;     // cambio cuffie o breve riapertura del mic: la call non è finita
        const string OffHook = "hid:000B:0020", OnHook = "hid:000B:0020:off";
        const int CallStartMs = 3000;         // entrando in call anche l'app di call può sganciare
        const int EchoMs = 400;               // reazioni immediate alla nostra segnalazione, non pressioni
        const int OffHookEchoMs = 1000;       // lo sgancio di conferma può tardare: se ne scarta uno solo
        const int CallRetryMs = 5000;         // le cuffie possono offrire il controllo chiamate solo a call avviata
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
        DialLink dial;
        long echoUntil, offHookEchoUntil;
        LiveLog live;
        int reclaims, micChanges;
        long lastReclaim, sessionRetryAt, callRetryAt;
        string lastOwner;
        AudioState audio = new AudioState();
        MicMeter meter;
        volatile bool budsMuted;
        bool polling, inCall, muted, learning, pressed, reopened, enabled = true;
        readonly Stopwatch clock = Stopwatch.StartNew();
        long lastPress = -DebounceMs, lastMicUse;

        bool Armed => enabled && inCall && audio.HeadsetConnected;

        public TrayApp()
        {
            ui.CreateControl();
            _ = ui.Handle;
            keyboard = new KeyboardHook(id => OnButton(id, L.T("tastiera", "keyboard")));
            raw = new RawButtons(id => OnButton(id, "HID"));

            var menu = new ContextMenuStrip();
            menu.Items.Add(status);
            menu.Items.Add(L.T("Registro in tempo reale", "Live log"), null, (s, e) => ShowLive());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Check(L.T("Attivo", "Enabled"), enabled, v => { enabled = v; if (!v) EndMute(); Refresh(); }));
            menu.Items.Add(Check(L.T("Segnale acustico", "Sound feedback"), Settings.Sounds, v => { Settings.Sounds = v; Settings.Save(); }));
            menu.Items.Add(Check(L.T("Rotella: scatto avanti e indietro", "Dial: one click forward and back"), Settings.Gesture, v => { Settings.Gesture = v; Settings.Save(); Refresh(); }));
            menu.Items.Add(Check(L.T("Pressione in modalità telefono", "Dial press in phone mode"), Settings.CallSignal, v => { Settings.CallSignal = v; Settings.Save(); Refresh(); }));
            menu.Items.Add(Check(L.T("Avvia con Windows", "Start with Windows"), AutoStart, v => AutoStart = v));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(L.T("Impara pulsante…", "Learn a button…"), null, (s, e) => StartLearning());
            menu.Items.Add(L.T("Ripristina pulsanti predefiniti", "Restore default buttons"), null, (s, e) => Settings.ResetButtons());
            menu.Items.Add(L.T("Apri impostazioni (riavvia dopo la modifica)", "Open settings (restart after editing)"), null, (s, e) => Open(Settings.FilePath));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(L.T("Esci", "Exit"), null, (s, e) => ExitThread());
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += (s, e) => ShowLive();

            quitWait = ThreadPool.RegisterWaitForSingleObject(quit, (s, t) => ui.BeginInvoke((Action)ExitThread), null, -1, true);
            showWait = ThreadPool.RegisterWaitForSingleObject(show, (s, t) => ui.BeginInvoke((Action)ShowLive), null, -1, false);

            learnTimeout.Tick += (s, e) => { StopLearning(); osd.Say(L.T("Nessun pulsante ricevuto", "No button received"), Color.DimGray); };
            poll.Tick += (s, e) => Poll();
            poll.Start();
            Log.Write(L.T("Avvio. Cuffie cercate: \"", "Started. Looking for headset: \"") + Settings.Headset + "\"");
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
                    Log.Write(next.HeadsetConnected ? L.T("Cuffie connesse", "Headset connected") : L.T("Cuffie non connesse", "Headset not connected"));
                audio = next;
                if (next.MicInUse)
                {
                    lastMicUse = clock.ElapsedMilliseconds;
                    if (!inCall) { inCall = true; reclaims = 0; pressed = reopened = false; lastOwner = null; Log.Write(L.T("Call iniziata, microfono in uso: ", "Call started, microphone in use: ") + next.MicNames); }
                }
                else if (inCall && clock.ElapsedMilliseconds - lastMicUse > CallEndGraceMs)
                {
                    inCall = false;
                    Log.Write(L.T("Call finita", "Call ended"));
                    EndMute();
                }
                // Cambio non nostro (mute nativo delle cuffie, impostazioni di Windows): va mostrato lo stesso.
                if (Armed && next.MicInUse && changesBefore == micChanges && next.MicOff != muted)
                {
                    muted = next.MicOff;
                    Log.Write(muted ? L.T("Cambio dall'esterno: microfono DISATTIVATO", "External change: microphone OFF") : L.T("Cambio dall'esterno: microfono ATTIVATO", "External change: microphone ON"));
                    Announce();
                }
                Refresh();
                if (session != null) await KeepControl();
            }
            catch (Exception e) { Log.WriteOnce(L.T("Lettura audio: ", "Reading audio: ") + e.Message); }
            finally { polling = false; }
        }

        /// <summary>
        /// I pulsanti Bluetooth arrivano solo alla sessione "corrente". Se un'altra app
        /// (browser, app di call) la prende durante la call, la nostra va riaperta.
        /// </summary>
        async Task KeepControl()
        {
            foreach (string change in await Task.Run(() => watcher.Poll())) Log.Write(L.T("Altra app: ", "Other app: ") + change);
            if (session == null) return;
            if (watcher.Current != lastOwner)
            {
                lastOwner = watcher.Current;
                Log.Write(L.T("Pulsanti multimediali assegnati a: ", "Media buttons assigned to: ") + (lastOwner == "" ? L.T("nessuno", "nobody") : lastOwner));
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

        void ShowLive()
        {
            if (live != null) { live.WindowState = FormWindowState.Normal; live.Activate(); return; }
            live = new LiveLog();
            live.FormClosed += (s, e) => live = null;
            live.Show();
            Refresh();
        }

        /// <summary>Sul thread UI. True = il tasto è nostro e non va passato alle altre app.</summary>
        bool OnButton(string id, string source)
        {
            // Pagina telephony: le pressioni possono arrivare alternate, sgancio e riaggancio; valgono entrambe.
            bool phone = call != null &&
                (id == OffHook || id == OnHook || id == "hid:000B:0021" || id == "hid:000B:002F");
            if (phone && IsEcho(id))
            {
                Task.Run(() => Log.Write(L.T("Risposta delle cuffie alla segnalazione: ", "Headset reply to the call signal: ") + id));
                return false;
            }
            if (phone && id == OnHook) RenewCall(); // dopo lo sgancio la call risulta già aperta
            if (id == "volume") return false;
            bool ours = learning || (Armed && (phone || Settings.Buttons.Contains(id)));
            // Il log su disco non deve rallentare l'hook di tastiera.
            Task.Run(() => Log.Write(L.T("Pulsante", "Button") + $" {id} ({source})" + (ours ? "" : L.T(" ignorato", " ignored"))));
            if (!ours) return false;

            long now = clock.ElapsedMilliseconds;
            bool repeat = now - lastPress < DebounceMs;
            lastPress = now;
            pressed = true;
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
                if (id == OffHook && now > lastPress) offHookEchoUntil = 0; // conferma già arrivata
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
            catch (Exception e) { Log.Write(L.T("Segnalazione call: ", "Call signal: ") + e.Message); }
        }

        async void StartCall(CallControl control)
        {
            ExpectEcho(CallStartMs);
            try { await Task.Run(() => control.Start()); }
            catch (Exception e) { Log.Write(L.T("Segnalazione call: ", "Call signal: ") + e.Message); }
        }

        void OnGesture()
        {
            if (!Armed) return;
            Log.Write(L.T("Rotella: scatto avanti e indietro", "Dial: click forward and back"));
            long now = clock.ElapsedMilliseconds;
            if (now - lastPress < DebounceMs) return;
            lastPress = now;
            Toggle();
            // Chi usa lo scatto probabilmente ha premuto a vuoto: si ristabilisce il collegamento telefonico.
            // Una volta per call, per non disturbare l'audio di chi usa solo lo scatto.
            if (pressed || reopened || call == null) return;
            reopened = true;
            ReopenCall();
        }

        void ReopenCall()
        {
            callRetryAt = clock.ElapsedMilliseconds + CallRetryMs;
            ExpectEcho(EchoMs);
            var current = call;
            Task.Run(() =>
            {
                try { current.Start(); }
                catch (Exception e) { Log.WriteOnce(L.T("Segnalazione call: ", "Call signal: ") + e.Message); }
            });
        }

        async void Toggle()
        {
            micChanges++;
            try
            {
                bool? result = await Task.Run(() => Audio.ToggleMute());
                if (result == null) { osd.Say(L.T("Nessun microfono trovato", "No microphone found"), Color.DimGray); return; }
                micChanges++;
                muted = result.Value;
                Log.Write(muted ? L.T("Microfono DISATTIVATO", "Microphone OFF") : L.T("Microfono ATTIVATO", "Microphone ON"));
                Announce();
                Refresh();
            }
            catch (Exception e)
            {
                Log.Write(L.T("Cambio stato del microfono non riuscito: ", "Could not switch the microphone: ") + e);
                osd.Say(L.T("Microfono: cambio NON riuscito", "Microphone: switch FAILED"), Color.DarkOrange);
            }
        }

        void Announce()
        {
            bool off = muted || budsMuted;
            osd.Say(off ? L.T("Microfono DISATTIVATO", "Microphone OFF") : L.T("Microfono ATTIVATO", "Microphone ON"), off ? Color.Firebrick : Color.SeaGreen);
            if (Settings.Sounds) new SoundPlayer(new MemoryStream(Wav.Tone(off ? 330 : 660, 130))).Play();
        }

        /// <summary>Le cuffie hanno spento o riacceso il loro microfono: lo si comunica all'app di call.</summary>
        void OnHeadsetMute(bool off)
        {
            if (!Armed || budsMuted == off) return;
            budsMuted = off;
            CallMute.Toggle();
            Announce();
            Refresh();
        }

        async void EndMute()
        {
            micChanges++;
            muted = false;
            try { await Task.Run(() => Audio.RestoreMuted()); }
            catch (Exception e) { Log.Write(L.T("Ripristino microfono: ", "Restoring microphone: ") + e.Message); }
        }

        void StartLearning()
        {
            learning = true;
            learnTimeout.Stop(); learnTimeout.Start();
            Refresh();
            osd.Say(L.T("Premi ora la rotella…", "Press the dial now…"), Color.SteelBlue, 20000);
        }

        void Learned(string id)
        {
            if (!learning) return;
            Settings.Buttons.Add(id);
            Settings.Save();
            StopLearning();
            Log.Write(L.T("Pulsante imparato: ", "Button learned: ") + id);
            osd.Say(L.T("Pulsante imparato: ", "Button learned: ") + id, Color.SteelBlue, 3000);
        }

        void StopLearning() { learning = false; learnTimeout.Stop(); Refresh(); }

        void Refresh()
        {
            bool wantSession = Armed || learning;
            if (wantSession && session == null && clock.ElapsedMilliseconds >= sessionRetryAt)
            {
                try { session = new MediaSession(id => ui.BeginInvoke((Action)(() => OnButton(id, L.T("sessione multimediale", "media session"))))); }
                catch (Exception e) { sessionRetryAt = clock.ElapsedMilliseconds + 5000; Log.WriteOnce(L.T("Sessione multimediale non disponibile: ", "Media session unavailable: ") + e); }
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

            if (enabled && audio.HeadsetConnected && dial == null)
                dial = new DialLink(DialLink.ConnectBluetooth);
            else if (!(enabled && audio.HeadsetConnected) && dial != null)
            {
                var old = dial;
                dial = null;
                Task.Run(() => old.Dispose());
            }
            if (dial != null) dial.Active = Armed;

            bool wantMeter = Armed && dial != null && dial.InternalMute;
            if (wantMeter && meter == null)
                meter = new MicMeter(Settings.Headset, () => muted, off => ui.BeginInvoke((Action)(() => OnHeadsetMute(off))));
            else if (!wantMeter && meter != null) { meter.Dispose(); meter = null; budsMuted = false; }

            bool wantCall = Armed && Settings.CallSignal;
            if (wantCall && call == null)
            {
                callRetryAt = clock.ElapsedMilliseconds + CallRetryMs;
                StartCall(call = new CallControl());
            }
            else if (wantCall && !call.Found && clock.ElapsedMilliseconds >= callRetryAt) ReopenCall();
            else if (!wantCall && call != null)
            {
                var old = call;
                call = null;
                Task.Run(() => old.Dispose());
            }

            bool off = muted || budsMuted;
            tray.Icon = !Armed ? idleIcon : off ? mutedIcon : liveIcon;
            status.Text = !enabled ? L.T("Disattivato", "Disabled")
                : !audio.HeadsetConnected ? L.T("Cuffie \"", "Headset \"") + Settings.Headset + L.T("\" non connesse", "\" not connected")
                : !inCall ? L.T("In attesa di una call", "Waiting for a call")
                : off ? L.T("In call: microfono DISATTIVATO", "In a call: microphone OFF") : L.T("In call: microfono attivo", "In a call: microphone on");
            live?.ShowState(status.Text, !Armed ? Color.DimGray : off ? Color.Firebrick : Color.SeaGreen);
            string tip = "Mute Controller - " + status.Text;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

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
            dial?.Dispose();
            meter?.Dispose();
            // Mai lasciare il microfono muto senza l'app che lo segnala.
            try { Task.Run(() => Audio.RestoreMuted()).Wait(3000); }
            catch (AggregateException e) { Log.Write(L.T("Ripristino microfono: ", "Restoring microphone: ") + e.InnerException?.Message); }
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
